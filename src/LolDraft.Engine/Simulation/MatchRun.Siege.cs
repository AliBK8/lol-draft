using LolDraft.Engine.Events;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Kuşatma ve throw (DESIGN.md §16.10): altında önde olan ve kapıya dayanan takım maçı erken bitirmeye gider. Önce kapı
/// (inhibitör), sonra Nexus (§8.61); tutulan kuşatmanın ardından savunan karşı atağa geçebilir.
/// </summary>
internal sealed partial class MatchRun
{
    private const int SiegeMinMinute = 16;
    private const int SiegeCooldownMinutes = 3;
    private const int SiegeSecond = 45;
    private const int SiegeMaxKills = 4;
    private const int ThrowMaxKills = 3;

    // Kuşatma şartı: takım altın farkı ≥ eşik (Baron buff'ı varken yarısı) ve bir koridorda dış + iç kule yıkılmış.
    // Eşik dk 20'den önce daha büyük: 16. dk 7.000 → dakikada −750 → 20. dk'dan sonra 4.000. Çok önde olan erken
    // bitirebilir, az önde olan 20'yi bekler. Eskiden kuşatma 20. dk'da açılıyordu: önde olanlar birikip maçların %12'si
    // tam 20. dk'da bitiyordu (DESIGN.md faz D).
    private const int SiegeFullMinute = 20;
    private const double SiegeGoldLead = 4000;
    private const double SiegeEarlyLeadPerMinute = 400;
    private const int SiegeTowersInLane = 2;

    // Savunanın ev sahibi avantajı: kule ve inhibitör altında savaşır, saldıranın d'si −3. Sadece önde olanı etkiler
    // (kuşatmaya önde olan gider); tutulursa throw: savunan kill ve ödül alır, fark kapanır. Faz D: önde olan farkı
    // fazla kolay maça çeviriyordu (15. dk 5.000+ önde %82, hedef ~%75). Konumlu simülasyonda 3 → 2: önde olan
    // kuşatmaya daha seyrek gelebiliyor (kule yürüyerek, objektif çağrıları), gelince biraz daha kolay kazansın
    // (erken comp denge turu, DENGE.md).
    private const double SiegeDefenseBonus = 2;

    // Buff'lar (DESIGN.md §16.7): Baron 3 dk kuşatma d +4 ve eşik yarıya; Elder 2 dk tüm takım savaşlarında d +6.
    private const double BaronBuffSeconds = 180;
    private const double BaronSiegeBonus = 4;
    private const double ElderBuffSeconds = 120;
    private const double ElderFightBonus = 6;

    // -9: maç başında "son kuşatma çok önceydi" (JS: lastSiege = -9).
    private int _lastSiegeMinute = -9;

    // Kuşatma tipleri (§8.61): kapı kuşatması (inhibitör) ve bitirme kuşatması (Nexus). Kapıyı kazanan, savunanın en
    // fazla 4'ü ayaktaysa (savaşta en az 1'i düştü) durmadan Nexus'a yürür; beşi de ayaktaysa maç sürer ve sonraki
    // kuşatma 2 dk sonra (kapı açık: bitirme kuşatması). Örnek: Mavi 24:45'te üst inhibitöre gelir, savaşı kill almadan
    // kazanır, inhibitör düşer; Kırmızı'nın beşi ayakta, maç sürer. 26:45'te Mavi bitirmeye gelir. 3 → 4 (§8.65):
    // geri dönüş bandın üstündeydi, kullanıcı "biraz geri al" dedi.
    private const int GateRunOnMaxDefenders = 4;
    private const int AfterGateCooldownMinutes = 2;

    // Son kuşatma kazanılmış bir kapı kuşatmasıysa (bekleme kısa).
    private bool _lastSiegeOpenedGate;

    // [taraf]: buff'ın bittiği oyun saniyesi (yoksa 0).
    private readonly double[] _baronUntil = new double[2];
    private readonly double[] _elderUntil = new double[2];

    private bool HasBaron(TeamSide side, double t) => _baronUntil[(int)side] > t;

    private bool HasElder(TeamSide side, double t) => _elderUntil[(int)side] > t;

    private void GiveBuff(TeamSide side, Objective objective, double t)
    {
        if (objective == Objective.Baron)
            _baronUntil[(int)side] = t + BaronBuffSeconds;
        else if (objective == Objective.Elder)
            _elderUntil[(int)side] = t + ElderBuffSeconds;
    }

    // 16. dk'dan sonra objektifsiz her dakika: kuşatma kararı 10. saniyede (şartlar o anki altına ve kulelere bakar), savaş
    // 45. saniyede. Konumlu simülasyon (§17.12): kararla iki takım kuşatma yerine çağrılır, savaşa yetişen girer.
    private const int SiegeCallSecond = 10;

    // Kuşatma çağrılan dakika (o dakika sayı üstünlüğüyle Baron'a başlanmaz).
    private int _siegeCalledMinute;

    // Sonraki dakikada objektif varsa kuşatma erken: çağrı 1., savaş 36. saniyede. Objektifin çağrısı bu dakikanın 55.
    // saniyesinde (savaştan 35 sn önce); kapı kuşatması o ana kadar biter (inhibitör ~44, Nexus koşusu 50). Eskiden bu
    // dakikada kuşatma hiç yoktu: önde olanın uygun dakikalarının ~%9'u gidiyordu, erken comp bitiremiyordu (DENGE.md).
    // Örnek: ejder 21:30 → 20. dakikada (19:00-19:59) kuşatma çağrısı 19:01, savaş 19:36, ejder çağrısı 19:55.
    private const int EarlySiegeCallSecond = 1;
    private const int EarlySiegeSecond = 36;

    private void ScheduleSiege(int minute)
    {
        if (minute < SiegeMinMinute || _objectiveAt.ContainsKey(minute))
            return;
        var early = _objectiveAt.ContainsKey(minute + 1);
        var callT = (minute - 1) * 60 + (early ? EarlySiegeCallSecond : SiegeCallSecond);
        var fightT = (minute - 1) * 60 + (early ? EarlySiegeSecond : SiegeSecond);
        At(callT, () => PlaySiege(minute, callT, fightT));
    }

    // Kuşatmanın şartları (altın farkı, kapı, bekleme); tutarsa çağrı ve savaş (RunSiege). Şartlar zar atmaz.
    private void PlaySiege(int minute, double callT, double fightT)
    {
        // Sayı üstünlüğüyle Baron'a başlanan dakika (MatchRun.Baron.cs) objektifli dakika sayılır: kuşatma yok.
        if (_baronMinute == minute)
            return;

        var t = callT;
        var lead = TeamGold(TeamSide.Blue, t) - TeamGold(TeamSide.Red, t);
        var attacker = lead > 0 ? TeamSide.Blue : TeamSide.Red;
        var needed = SiegeLeadNeeded(minute) / (HasBaron(attacker, t) ? 2 : 1);
        // Hızlı bitir planı: eşik ×0,75 (uyumla ölçekli), kuşatmalar arası bekleme 1 dk kısa (Tactics.cs).
        var tactics = Tactics(attacker);
        if (tactics.Knobs.SiegeLeadDiscount > 0)
            needed *= tactics.SiegeLeadFactor;

        var cooldown = _lastSiegeOpenedGate ? AfterGateCooldownMinutes : SiegeCooldownMinutes;
        if (Math.Abs(lead) < needed || !AtTheGates(attacker)
            || minute - _lastSiegeMinute < cooldown - tactics.Knobs.SiegeCooldownCut)
            return;

        _siegeCalledMinute = minute;
        MusterSiege(attacker, fightT, callT);
        At(fightT, () => RunSiege(attacker, minute, fightT));
    }

    /// <summary>
    /// Kuşatma çağrısı: iki takımın yaşayanları savunanın o koridordaki inhibitör kulesine (bitirmede Nexus'a giden
    /// koridordan; koridorsuzsa üssüne). Ace'den sonra bitirmeye yürüyüşte de (MatchRun.FollowUp.cs).
    /// </summary>
    private void MusterSiege(TeamSide attacker, double fightT, double callT)
    {
        var defender = attacker.Opponent();
        var lane = SiegeLane(attacker, HasOpenBase(attacker));
        _siegeLanes[fightT] = lane;
        var node = lane is { } l ? Node($"{Name(defender)}-{Name(l)}-2") : _world.Base(defender);
        Muster(fightT, callT, node, node, _blue.Champions.Concat(_red.Champions));
    }

    // Çağrıda seçilen kuşatma koridoru (anahtar savaşın saniyesi). Kuşatma, hâlâ uygunsa bu koridordan olur: arada
    // düzen değişse de (24:30 geç oyun kararı) takım çağrıldığı kapıda. Eskiden kuşatma anında yeniden seçiliyordu:
    // takım bot kapısında toplanıp mid'e kuşatma yazılıyordu, inhibitöre yürüyüş objektif çağrısına takılıyordu.
    private readonly Dictionary<double, Lane> _siegeLanes = [];

    // Kuşatmanın kendisi: şartlar tuttu (PlaySiege) ya da ace'den sonra bitirmeye gidildi (MatchRun.FollowUp.cs, şart yok).
    // Zar sırası: başarı, sonra kill sayısı (kill'ler kendi saniyelerinde).
    private void RunSiege(TeamSide attacker, int minute, double t)
    {
        var defender = attacker.Opponent();
        var tactics = Tactics(attacker);
        _lastSiegeOpenedGate = false;
        _lastSiegeMinute = minute;
        // Başarı ihtimali = takım savaşı ihtimali (Baron buff'ı kuşatmada +4, K6 poke), önde olanın tarafından.
        // Savaşta olmayanlar: kuşatmaya yetişemeyen (§17.6); çağrı yoksa (eski kural) herkes. Saldıranlardan kimse
        // yetişemiyorsa kuşatma yok.
        var absent = NotInFight(t);
        var arrivals = Arrivals(t);
        if (AliveAt(attacker, t).All(absent.Contains))
            return;
        var probability = FightProbability(attacker, minute, t, FightKind.Siege, absent, report: RuleContext.Siege);

        // Kuşatmanın türü (§8.61): saldıranın açık inhibitörü varsa bitirme kuşatması (Nexus), yoksa kapı kuşatması
        // (inhibitör). Kapıyı kazanan ancak savunanı dağıttıysa maçı bitirir; dar kazandıysa bitirmek için bir kuşatma
        // daha gerekir, savunanın arada bir şansı daha olur.
        var finishing = HasOpenBase(attacker);
        var lane = _siegeLanes.TryGetValue(t, out var called) && IsSiegeLane(attacker, called, finishing) ? called : SiegeLane(attacker, finishing);
        _events.Add(new SiegeEvent(t, "", attacker, Lead: 20, Tail: 4, lane));

        if (SiegeRng.NextDouble() < probability)
        {
            ScheduleFightKills(SiegeRng, attacker, t, SiegeMaxKills, absent, arrivals: arrivals);
            if (!finishing)
            {
                // Kapı kuşatması kazanıldı: o koridorun inhibitörü düşer (kule altını, puan yazmaz: savaşın görünür sonucu).
                // Savunanın ayakta kalanı azsa (kill'ler t + 2..t + 6.5'te çözülmüş olur) saldıran Nexus'a yürür.
                _lastSiegeOpenedGate = true;
                // Arada (t..t + 8) koridorun kule baskısı inhibitörü yıktıysa ikinci kez yıkılmaz.
                // İnhibitör savaşa katılan saldıranların ilki dibine varınca düşer (konumlu simülasyon, §17.12).
                At(t + 8, () =>
                {
                    if (_towersDestroyed[(int)attacker, (int)lane] < TowersPerLane)
                        TakeTowerOnFoot(attacker, lane, t + 8, $"{attacker.DisplayName()} kuşatmayı kazandı, {LaneName(lane)} koridorda", scored: false,
                            [.. AliveAt(attacker, t + 8).Except(absent)]);
                });
                At(t + 14, () =>
                {
                    // Kapıdan Nexus'a: inhibitör gerçekten düştüyse (yürüyerek, §17.12) ve savunanın ayakta kalanı azsa.
                    if (AliveAt(defender, t + 14).Count > GateRunOnMaxDefenders || _towersDestroyed[(int)attacker, (int)lane] < TowersPerLane)
                        return;
                    _events.Add(new NexusEvent(t + 14,
                        $"{attacker.DisplayName()} kapıyı açıp durmadı ve Nexus'u yıktı, maç {minute}. dakikada bitti", attacker, probability));
                    EndMatch(new MatchEnd(minute, attacker, MatchEndKind.Siege, probability));
                });
                return;
            }

            At(t + 8, () =>
            {
                _events.Add(new NexusEvent(t + 8,
                    $"{attacker.DisplayName()} kuşatmayı kazandı ve Nexus'u yıktı, maç {minute}. dakikada bitti", attacker, probability));
                EndMatch(new MatchEnd(minute, attacker, MatchEndKind.Siege, probability));
            });
            return;
        }

        // Throw: savunan kuşatmayı tutar ve kill'leri alır. Önde olanları keser, ödüllerini toplar: fark kendiliğinden
        // kapanır (eskiden sabit +10 puan). Maç sürer.
        // Hızlı bitir planıyla tutulan kuşatma daha pahalı: savunan bir kill fazla alabilir.
        ScheduleFightKills(SiegeRng, defender, t, ThrowMaxKills + tactics.Knobs.ThrowExtraKills, absent, arrivals: arrivals);
        var goal = finishing ? "bitirmeye" : "inhibitöre";
        At(t + 6, () => _events.Add(new ThrowEvent(t + 6,
            $"{attacker.DisplayName()} {goal} gitti ama {defender.DisplayName()} savunmayı tuttu. Throw!", defender, 1 - probability)));
        ScheduleCounterPush(defender, attacker, t + 6);
    }

    // Karşı atak (§8.61, geride olanın dönüş yolu): throw'dan 12 sn sonra saldıranlardan en az 2 kişi ölüyse savunan
    // karşıya iter ve en çok kulesi kalmış koridorda sıradaki kuleyi alır (kule altını; puan yazmaz). Örnek: Kırmızı
    // inhibitöre gelir, Mavi tutar ve üçünü indirir; Mavi 12 sn sonra mid'de Kırmızı'nın dış kulesini yıkar (+450 altın).
    // Zar yok: şart ölü sayısı (kill'ler kendi saniyelerinde çözülmüş olur).
    private void ScheduleCounterPush(TeamSide defender, TeamSide attacker, double throwT)
    {
        var pushT = throwT + PostFightPushDelay;
        At(pushT, () =>
        {
            if (Team(attacker).Champions.Count(c => !_deaths.IsAlive(c, pushT)) < PostFightMinDead)
                return;

            // Baron'dan sonraki itiş gibi: en çok kulesi kalmış koridor (eşitlikte mid, top, bot).
            if (PushLane(defender, Objective.Baron) is { } target)
                TakeTowerOnFoot(defender, target, pushT, $"{defender.DisplayName()} throw'un ardından karşı atakla {LaneName(target)} koridorda",
                    scored: false, AliveAt(defender, pushT));
        });
    }

    // Açık üs: en az bir koridorda inhibitör de yıkılmış (o koridorun üç yapısı).
    private bool HasOpenBase(TeamSide side) => Lanes.Any(lane => _towersDestroyed[(int)side, (int)lane] >= TowersPerLane);

    // Baron'suz eşik: 16. dk 7.000, 17. 6.250, 18. 5.500, 19. 4.750, 20+ 4.000.
    internal static double SiegeLeadNeeded(int minute) =>
        SiegeGoldLead + SiegeEarlyLeadPerMinute * Math.Max(0, SiegeFullMinute - minute);

    // Kapıya dayanmak: en az bir koridorda dış ve iç kule yıkılmış.
    private bool AtTheGates(TeamSide side) =>
        Lanes.Any(lane => _towersDestroyed[(int)side, (int)lane] >= SiegeTowersInLane);

    // Kuşatmanın koridoru (DESIGN.md §4.11): Grup düzenindeki takım grubun koridorundan girer (kapısı açıksa); yoksa en
    // çok kulesi yıkılmış açık koridor (eşitlikte mid, top, bot). Bitirme kuşatması inhibitörü düşmüş koridordan,
    // kapı kuşatması inhibitörü ayakta olan koridordan (§8.61). İhtimal koridora göre değişmez.
    private Lane SiegeLane(TeamSide side, bool finishing)
    {
        var open = ((Lane[])[Lane.Mid, Lane.Top, Lane.Bot]).Where(l => IsSiegeLane(side, l, finishing)).ToList();
        if (_layout[(int)side] == MapLayout.Group && _posts[(int)side][0] is { } group && open.Contains(group))
            return group;
        return open.MaxBy(l => _towersDestroyed[(int)side, (int)l]);
    }

    // Koridor kuşatmaya uygun mu: bitirmede inhibitörü düşmüş, kapıda dış ve iç kulesi düşmüş, inhibitörü ayakta.
    private bool IsSiegeLane(TeamSide side, Lane lane, bool finishing)
    {
        var destroyed = _towersDestroyed[(int)side, (int)lane];
        return finishing ? destroyed >= TowersPerLane : destroyed == SiegeTowersInLane;
    }
}
