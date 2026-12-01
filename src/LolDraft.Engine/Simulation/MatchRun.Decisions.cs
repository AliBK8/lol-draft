using LolDraft.Engine.Events;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Maç içi karar anları (DESIGN.md §4.10 ②). Kararlar zar atmaz ve kendi saniyelerinden önce hiçbir şeyi değiştirmez;
/// bu yüzden karardan önceki olaylar cevaptan bağımsız (aynı seed, aynı olaylar; DecisionTests).
///
/// Objektif kararı (F2 ejder ve Elder): sonucundan bir dakika önce (karar 13:30, ejder 14:30). Baron kararı yok:
/// Baron'u rakipsiz bırakmak her durumda kötüydü (buff kuşatmayı bitiriyor, takas karşılık olamıyor; ölçümde savaş
/// geride bile ~10 puan iyi). Asıl hâli "savaş / bırak / beklet" ile sonraya (DENGE.md).
///   Mavi ↓ / Kırmızı →  | Savaş                                | Takas
///   Savaş               | takım savaşı (bugünkü kural)         | Mavi objektifi rakipsiz alır, Kırmızı karşı yanda iter
///   Takas               | tersi                                | ikisi de bırakır: güvenli farm, objektif 1 dk sonra savaşla
///
/// Geç oyun kararı (F3): 24:30'da bir kez, split mi grup mu. Seçim takımın harita düzenini (§4.11) 3 dakika tutar:
/// Split → 1-4 (splitçi yan koridorda), Grupla → Grup. Kazanç ve bedel düzen kurallarından: yan koridor baskısı ve
/// arkadan kapatma ya da 5'e 4 objektif ve kuşatma.
/// </summary>
internal sealed partial class MatchRun
{
    // Objektif kararı 14. dakikadan sonraki (düzen dönemi) ejder ve Elder'de; sonucun saniyesinden 60 sn önce.
    private const int DecisionMinMinute = 15;
    private const int DecisionLeadSeconds = 60;

    // Takasta (ve ikisi de bırakınca) yaşayan herkes bu kadar CS'lik güvenli farm alır (20 altın/CS: kişi başı 60).
    private const double TradeFarmCs = 3;

    // Geç oyun kararı: 25. dakikanın 30. saniyesinde (24:30); düzen kararın dakikası dahil 3 dakika tutulur.
    private const int LateDecisionMinute = 25;
    private const int LateDecisionSecond = 30;
    private const int LateHoldMinutes = 3;

    private readonly IReadOnlyList<DecisionAnswer> _answers;
    private readonly bool _interactive;
    private int _decisionCount;
    private DecisionPoint? _pending;

    // Objektif dakikası → kararın cevabı; takas eden takımın dizilişi (yuva sırasıyla koridor; null: alınacak kule yok);
    // kararsız (yeniden açılan) objektif dakikaları.
    private readonly Dictionary<int, DecisionAnswer> _calls = [];
    private readonly Lane?[]?[] _tradePosts = new Lane?[]?[2];
    private readonly HashSet<int> _noDecision = [];

    private void ScheduleDecision(int minute)
    {
        // Geç oyun önce: aynı saniyedeki objektif kararının takası düzeni onun üstüne yazar (daha özel).
        if (minute == LateDecisionMinute)
        {
            var lateT = (minute - 1) * 60 + LateDecisionSecond;
            At(lateT, () => PlayLateDecision(minute, lateT));
        }

        // Bu dakikanın 30. saniyesinde, bir sonraki dakikanın ejder ya da Elder'i için karar (sonuç 60 sn sonra).
        var fightMinute = minute + 1;
        if (fightMinute < DecisionMinMinute || _noDecision.Contains(fightMinute)
            || !_objectiveAt.TryGetValue(fightMinute, out var objective) || ObjectiveKindOf(objective) is not { } kind)
            return;

        var fightT = (fightMinute - 1) * 60 + ObjectiveSecond;
        var t = fightT - DecisionLeadSeconds;
        At(t, () => PlayObjectiveDecision(fightMinute, objective, kind, t, fightT));
    }

    private static DecisionKind? ObjectiveKindOf(Objective objective) => objective switch
    {
        Objective.Dragon or Objective.Elder => DecisionKind.Dragon,
        _ => null,
    };

    // Kararın cevabı: girdide varsa o (türüne uygun olmalı), yoksa etkileşimli simülasyon durur (null), değilse planın
    // varsayılanı. Kararın olayı cevapla birlikte yazılır. decider: tek taraflı kararda seçen takım (§8.64); diğerinin
    // cevabına motor bakmaz.
    private DecisionAnswer? Resolve(DecisionKind kind, double t, double resultT, Objective? objective, DecisionAnswer defaults,
        TeamSide? decider = null)
    {
        var index = _decisionCount++;
        DecisionAnswer answer;
        if (index < _answers.Count)
        {
            answer = _answers[index];
            if (!Decisions.IsValid(kind, answer.Blue) || !Decisions.IsValid(kind, answer.Red))
                throw new ArgumentException($"{index}. karar ({kind}) için seçenek geçersiz.", nameof(MatchInput.Decisions));
        }
        else if (_interactive)
        {
            // Cevap yok: simülasyon burada durur (Play döngüsü _pending'i görür).
            _pending = new DecisionPoint(index, kind, t, resultT, objective, defaults.Blue, defaults.Red, decider);
            return null;
        }
        else
        {
            answer = defaults;
        }

        _events.Add(new DecisionEvent(t, DecisionText(kind, objective, answer, decider), index, kind, objective, answer.Blue, answer.Red));
        return answer;
    }

    private void PlayObjectiveDecision(int fightMinute, Objective objective, DecisionKind kind, double t, double fightT)
    {
        var defaults = new DecisionAnswer(Tactics(TeamSide.Blue).Knobs.DragonCall, Tactics(TeamSide.Red).Knobs.DragonCall);
        if (Resolve(kind, t, fightT, objective, defaults) is not { } answer)
            return;

        _calls[fightMinute] = answer;

        // Takas eden yerini hemen alır (ekranda bir dakika yürür): bir takas varsa takas eden kule koridorunda Grup;
        // ikisi de bırakırsa iki takım da koridorlarında farm. Savaşan takımın düzeni değişmez (savaşta herkes çukurda).
        foreach (var side in (TeamSide[])[TeamSide.Blue, TeamSide.Red])
        {
            var call = side == TeamSide.Blue ? answer.Blue : answer.Red;
            if (call != DecisionOption.Trade)
                continue;

            _layoutHoldUntil[(int)side] = Math.Max(_layoutHoldUntil[(int)side], fightMinute);
            if (answer.Blue == answer.Red)
            {
                SetLayout(side, MapLayout.Lanes, StandardPosts, t);
                continue;
            }

            var posts = TradePosts(side, objective);
            _tradePosts[(int)side] = posts;
            if (posts is null)
                SetLayout(side, MapLayout.Group, [.. Enumerable.Repeat<Lane?>(FarSide(objective), 5)], t);
            else
            {
                SetLayout(side, posts.Distinct().Count() == 1 ? MapLayout.Group : MapLayout.OneFour, posts, t);
                // Bölünmüş takasta ortadaki grup ejder anına kadar takasın işinde (meşgul): ortadaki kuleyi takasın zarı
                // belirler. Meşgul sayılmayınca anlatıcının koridor fırsatları boş ortayı aynı dakikada ikinci kez
                // ödüllendiriyordu (Split planı %53,7). Bütün takım meşgul sayılınca da farmı kesildi, takas her durumda
                // kötü oldu (Split %44,3). Uzak koridordaki grup eskiden olduğu gibi oynar (DENGE.md).
                if (posts.Distinct().Count() > 1)
                    MarkAway(Team(side).Champions.Where((c, slot) => posts[slot] == Lane.Mid && _deaths.IsAlive(c, t)), fightT);
            }
        }
    }

    // Çukurun yanındaki ve öbür yandaki koridor: ejder/Elder çukuru alt yarıda, Baron üst yarıda.
    private static Lane PitSide(Objective objective) => objective == Objective.Baron ? Lane.Top : Lane.Bot;

    private static Lane FarSide(Objective objective) => objective == Objective.Baron ? Lane.Bot : Lane.Top;

    // Takasın dizilişi (§8.59, kullanıcı notu: beşi birden üste gidip çoğu zaman kule bile alamıyordu): çukurdan uzak
    // yanda ve ortada kule varsa takım bölünür, yazı-tura ile 4-1 (dördü uzak yanda, midci ortada) ya da 3-2 (top,
    // ormancı, adc uzak yanda; midci ve support ortada). Her grup kendi koridorunda kendi kişi sayısıyla kule dener
    // (TowerChance): 4-1 dış kulelerde %60 + %20, 3-2 %50 + %35. Sadece birinde kule kaldıysa beşi oraya (eski kural);
    // ikisinde de yoksa null (gider ama alacak kule yok). Yuva sırası: top, orman, mid, adc, support.
    // Zar: kule akışından, sadece takas seçildiyse (karardan önceki olaylar etkilenmez).
    private Lane?[]? TradePosts(TeamSide side, Objective objective)
    {
        var far = FarSide(objective);
        var farOpen = _towersDestroyed[(int)side, (int)far] < TowersPerLane;
        var midOpen = _towersDestroyed[(int)side, (int)Lane.Mid] < TowersPerLane;
        if (farOpen && midOpen)
        {
            return TowerRng.NextDouble() < 0.5
                ? [far, far, Lane.Mid, far, far]
                : [far, far, Lane.Mid, far, Lane.Mid];
        }

        if (farOpen || midOpen)
            return [.. Enumerable.Repeat<Lane?>(farOpen ? far : Lane.Mid, 5)];
        return null;
    }

    private void SetLayout(TeamSide side, MapLayout layout, Lane?[] posts, double t)
    {
        if (layout == _layout[(int)side] && posts.SequenceEqual(_posts[(int)side]))
            return;
        _layout[(int)side] = layout;
        _posts[(int)side] = posts;
        _events.Add(new LayoutEvent(t, "", side, layout, posts));
        _world.HomeChanged(t);
    }

    // Objektif dakikasında: karar savaşsız sonuçlandıysa onu oynar ve true döner (savaş yok).
    private bool PlayDecisionOutcome(int minute, Objective objective, double t)
    {
        if (!_calls.TryGetValue(minute, out var call) || (call.Blue == DecisionOption.Fight && call.Red == DecisionOption.Fight))
            return false;

        if (call.Blue == DecisionOption.Trade && call.Red == DecisionOption.Trade)
        {
            // İkisi de bıraktı: kimse almaz, herkes güvenli farm; objektif bir dakika sonra kararsız savaşla açılır.
            foreach (var champion in (IEnumerable<ChampionProfile>)[.. AliveAt(TeamSide.Blue, t), .. AliveAt(TeamSide.Red, t)])
                AddFarm(champion, TradeFarmCs);
            if (PlanObjective(minute + 1, objective) is { } next)
                _noDecision.Add(next);
            return true;
        }

        var taker = call.Blue == DecisionOption.Fight ? TeamSide.Blue : TeamSide.Red;
        var trader = taker.Opponent();
        if (AliveAt(taker, t).Count == 0)
        {
            // Alacak kimse kalmadı (hepsi öldü): objektif kararsız savaşla bir dakika sonra.
            if (PlanObjective(minute + 1, objective) is { } next)
                _noDecision.Add(next);
        }
        else
        {
            // Rakipsiz: puanı, altını, buff'ı ve ejder sayısı savaşla alınmış gibi; kill yok.
            _scores.Add(Category(objective), taker.Sign() * Value(objective));
            _events.Add(new ObjectiveEvent(t, $"{taker.DisplayName()} {Accusative(objective)} rakipsiz aldı", objective, taker,
                Probability: 1, Contested: false));
            GiveObjectiveGold(taker, objective);
            GiveBuff(taker, objective, t);
            MarkAway(AliveAt(taker, t), t + AwayAfterFightSeconds);
            if (objective is Objective.Dragon or Objective.Elder)
                AfterDragonOrElder(objective, taker, minute, t);

            // Çukurdaki takım objektiften sonra çukurun yanındaki koridoru iter (savunan karşı yanda): bırakmanın bedeli.
            // Bu kural olmadan takas her durumda biraz iyiydi; önde olanın savaşmasının ödülü yoktu (DENGE.md).
            var pushT = t + PostFightPushDelay;
            var pit = PitSide(objective);
            At(pushT, () => TryGroupPush(taker, pit, pushT,
                $"{taker.DisplayName()} {Genitive(objective)} ardından {LaneName(pit)} koridorda"));
        }

        PlayTradePush(trader, objective, t);
        return true;
    }

    // Takas: her grup kendi koridorunda boş koridor baskısı, kule baskısının kuralıyla (MatchRun.Towers.cs TowerChance;
    // savunan çukurda, karşıda kimse yok). Kule altını bir kule altını (MatchRun.Gold.cs): herkese 50, yıkan gruba
    // kalan 200 (toplam 450); iki kule iki kule altını: fark ancak o kadar kapanır.
    // Kule düşmeyen grup dalgaları toplar (güvenli farm). Kesin kule ilk denemede takası baskın yapıyordu (kule kapıyı
    // açıp kuşatmayı öne çekiyordu, önde olan bile savaşmak yerine takası seçmeliydi; DENGE.md, ejder kararı): kule
    // yine zarla.
    private void PlayTradePush(TeamSide trader, Objective objective, double t)
    {
        if (_tradePosts[(int)trader] is not { } posts)
            return;

        var team = Team(trader).Champions;
        foreach (var lane in posts.Distinct().OfType<Lane>())
        {
            var group = team.Where((c, slot) => posts[slot] == lane && _deaths.IsAlive(c, t)).ToList();
            if (group.Count == 0
                || TryGroupPush(trader, lane, t, $"{trader.DisplayName()} {Accusative(objective)} bırakıp takasta {LaneName(lane)} koridorda", group))
                continue;

            foreach (var champion in group)
                AddFarm(champion, TradeFarmCs);
            _events.Add(new CsEvent(t, $"{trader.DisplayName()} takasta {LaneName(lane)} koridorda dalgaları topladı", trader, lane));
        }
    }

    // Boş koridorda grup baskısı: yaşayan herkes (ya da verilen grup), karşıda kimse yok. Kule düştüyse true.
    // Zar sırası: kule (kule akışından; sadece kule ve yaşayan varsa). Grup verildiyse kule altını o grubun.
    private bool TryGroupPush(TeamSide side, Lane lane, double t, string text, IReadOnlyList<ChampionProfile>? group = null)
    {
        var count = group?.Count ?? AliveAt(side, t).Count;
        var tier = _towersDestroyed[(int)side, (int)lane];
        if (count == 0 || tier >= TowersPerLane || TowerRng.NextDouble() >= TowerChance(count, 0, tier))
            return false;

        TakeTowerOnFoot(side, lane, t, text, scored: true, group ?? AliveAt(side, t), group);
        return true;
    }

    // Objektif öncesi pusu sadece iki takım da çukura giderken (takasta çukurda pusu yok).
    private bool IsContested(int minute) =>
        !_calls.TryGetValue(minute, out var call) || (call.Blue == DecisionOption.Fight && call.Red == DecisionOption.Fight);

    // Geç oyun kararı (F3): Split → 1-4, Grupla → Grup; kararın dakikası dahil 3 dakika, objektif takası üstüne yazabilir.
    private void PlayLateDecision(int minute, double t)
    {
        var defaults = new DecisionAnswer(LateCall(TeamSide.Blue), LateCall(TeamSide.Red));
        if (Resolve(DecisionKind.LateGame, t, t, null, defaults) is not { } answer)
            return;

        foreach (var side in (TeamSide[])[TeamSide.Blue, TeamSide.Red])
        {
            var call = side == TeamSide.Blue ? answer.Blue : answer.Red;
            var layout = call == DecisionOption.Split ? MapLayout.OneFour : MapLayout.Group;
            _layoutHoldUntil[(int)side] = Math.Max(_layoutHoldUntil[(int)side], minute + LateHoldMinutes - 1);
            // Bekleme bitince düzen seçici kaldığı yerden sürer.
            _nextLayoutMinute[(int)side] = minute + LateHoldMinutes;
            SetLayout(side, layout, Posts(side, layout, minute), t);
        }
    }

    // Geç oyunda seçmeyenin cevabı: Split planı split, Hızlı bitir grup; diğerleri draft'tan (splitçinin split etiketi
    // ≥ 2 ise split, değilse grup).
    private DecisionOption LateCall(TeamSide side) => Tactics(side).Plan switch
    {
        GamePlan.Split => DecisionOption.Split,
        GamePlan.FastFinish => DecisionOption.Group,
        _ => Splitter(Team(side)).Tags.Split >= StrongSplitTag ? DecisionOption.Split : DecisionOption.Group,
    };

    private static string DecisionText(DecisionKind kind, Objective? objective, DecisionAnswer answer, TeamSide? decider)
    {
        if (decider is { } side)
        {
            var call = side == TeamSide.Blue ? answer.Blue : answer.Red;
            return call switch
            {
                DecisionOption.Chase => $"Savaş sonrası kararı: {side.DisplayName()} kaçanları kovalıyor",
                DecisionOption.Push => $"Savaş sonrası kararı: {side.DisplayName()} kuleye dönüyor",
                DecisionOption.Finish => $"Rakip dağıldı! {side.DisplayName()} bitirmeye gidiyor",
                _ => $"Rakip dağıldı! {side.DisplayName()} kuleyi alıp geri çekiliyor",
            };
        }

        if (kind == DecisionKind.LateGame)
        {
            static string Word(DecisionOption o) => o == DecisionOption.Split ? "split" : "grup";
            return answer.Blue == answer.Red
                ? $"Geç oyun kararı: iki takım da {Word(answer.Blue)}"
                : $"Geç oyun kararı: Mavi {Word(answer.Blue)}, Kırmızı {Word(answer.Red)}";
        }

        var name = objective switch
        {
            Objective.Elder => "Elder",
            Objective.Baron => "Baron",
            _ => "Ejder",
        };
        return (answer.Blue, answer.Red) switch
        {
            (DecisionOption.Fight, DecisionOption.Fight) => $"{name} kararı: iki takım da çukura gidiyor",
            (DecisionOption.Trade, DecisionOption.Trade) => $"{name} kararı: iki takım da çukuru bırakıp farm ediyor",
            (DecisionOption.Fight, _) => $"{name} kararı: Mavi çukura, Kırmızı takasa gidiyor",
            _ => $"{name} kararı: Kırmızı çukura, Mavi takasa gidiyor",
        };
    }

    // "ejderin", "Baron'un", "Elder ejderinin"
    private static string Genitive(Objective objective) => objective switch
    {
        Objective.Dragon => "ejderin",
        Objective.Elder => "Elder ejderinin",
        Objective.Baron => "Baron'un",
        _ => throw new ArgumentOutOfRangeException(nameof(objective)),
    };
}
