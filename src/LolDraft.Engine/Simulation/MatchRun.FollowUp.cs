using LolDraft.Engine.Events;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Kazanılan savaştan sonraki karar (DESIGN.md §4.10 ②, §8.64): 20. dakikadan sonra objektif savaşını kazanan, savaştan
/// 12 sn sonra kaybedenlerin en az 2'si ölüyse (eski savaş sonrası itişin şartı) ne yapacağını seçer. Tek taraflı: sadece
/// kazanan seçer, kaybeden bekler. İki karar türü:
///
///   Savaş sonrası (Chase): kaybedenden ayakta kalan var (ve ace kararı değil).
///     Kuleye dön (Push, varsayılan): yakındaki kule (eski savaş sonrası itiş, bit bit aynı).
///     Kovala (Chase): kule yok; 6 sn sonra her kaçan, kovalayanla kaçanın sayı farkına göre yakalanabilir:
///       p = %40 + %10 × (kovalayan − kaçan), %10-%90. Hiçbiri yakalanmazsa kovalama yarı yarıya ters döner: kaçanlardan
///       biri kovalayanlardan birini indirir. Örnek: 4 kovalayan, 1 kaçan: %70 (fed carry'nin shutdown'ı kuleden iyi).
///       3'e 2: kaçan başına %50, ortalama 1 kill. (%45'te kovala başa başta kuleden 3 puan iyiydi, DENGE.md.)
///
///   Ace (Ace): kaybedenin en fazla 1'i ayakta (tam ace bu motorda seyrek: 100 maçta 1) ve kazanan kapıya dayanmış (bir
///   koridorda dış + iç kule yıkık), dk ≥ 16.
///     Reset (varsayılan; Hızlı bitir planında Bitir): yakındaki kule (eski kural).
///     Bitir (Finish): 28 sn yürüyüş (çukurdan üsse), sonra şartsız kuşatma (altın eşiği ve bekleme yok; kapı ya da
///       bitirme, §8.61) o an dirilmiş savunanlarla. Doğma süresi 10 + dakika sn, savaşın kill'leri t + 2..6,5'te, karar
///       t + 12'de: 25. dakikada ilk ölenler kuşatmaya yetişir (bitirmek riskli), 30. dakikada kimse yetişmez (%90, ihtimal
///       tavanı). 20 sn'de bitir her durumda reset'ten 10-17 puan iyiydi (karar yoktu); 28 sn'de önde ve başa başta fark
///       hata payında, geride olan için bitir iyi (geri dönüş, DENGE.md).
/// Kararlar zar atmaz; Kovala'nın zarları objektif akışından ve sadece Kovala seçilince (varsayılanla oynanan maç kararsız
/// motorla aynı olayları üretir, karar olayı hariç).
/// </summary>
internal sealed partial class MatchRun
{
    private const int FollowUpMinMinute = 20;
    private const double ChaseSeconds = 6;
    private const double ChaseBaseChance = 0.4;
    private const double ChaseChancePerPlayer = 0.1;
    private const double ChaseTurnChance = 0.5;
    private const double FinishWalkSeconds = 28;
    private const int AceMaxStanding = 1;

    // Objektif savaşından sonra (son savaş hariç): 20. dakikadan önce eski savaş sonrası itiş, sonra karar.
    private void ScheduleFollowUp(TeamSide winner, Objective objective, IReadOnlyList<ChampionProfile> losers, double t, int minute)
    {
        if (minute < FollowUpMinMinute)
        {
            SchedulePostFightPush(winner, objective, losers, t);
            return;
        }

        var decideT = t + PostFightPushDelay;
        At(decideT, () => PlayFollowUp(winner, objective, losers, decideT));
    }

    private void PlayFollowUp(TeamSide winner, Objective objective, IReadOnlyList<ChampionProfile> losers, double t)
    {
        // Eski itişin şartı: kaybedenlerden en az 2'si ölü değilse ne itiş ne karar.
        if (losers.Count(c => !_deaths.IsAlive(c, t)) < PostFightMinDead)
            return;

        var loser = winner.Opponent();
        var minute = (int)(t / 60) + 1;
        var standing = AliveAt(loser, t).Count;
        var ace = standing <= AceMaxStanding && AtTheGates(winner) && minute >= SiegeMinMinute;
        if (AliveAt(winner, t).Count == 0 || (!ace && standing == 0))
        {
            // Kazananda ayakta kimse yok ya da kaçan yok ve kapı uzak: karar yok, eski itiş.
            TakePostFightTower(winner, objective, t);
            return;
        }

        var kind = ace ? DecisionKind.Ace : DecisionKind.Chase;
        var call = ace ? AceCall(winner) : DecisionOption.Push;
        var other = ace ? DecisionOption.Reset : DecisionOption.Push;
        var defaults = winner == TeamSide.Blue ? new DecisionAnswer(call, other) : new DecisionAnswer(other, call);
        var resultT = t + (ace ? FinishWalkSeconds : ChaseSeconds);
        if (Resolve(kind, t, resultT, null, defaults, decider: winner) is not { } answer)
            return;

        switch (winner == TeamSide.Blue ? answer.Blue : answer.Red)
        {
            case DecisionOption.Chase:
                // Kovalama (§17.12): kaçanlar kendi ormanlarına (çukurun yarısı) koşar, kovalayanlar peşinden.
                Gather([.. AliveAt(winner, t), .. AliveAt(loser, t)], t,
                    CampNode(loser, JungleHalfCamp(loser, top: objective is Objective.Herald or Objective.Baron)));
                At(resultT, () => PlayChase(winner, resultT));
                break;
            case DecisionOption.Finish:
                // Yürüyüş sırasında maç bittiyse (başka bir kuşatma) zaman çizelgesi zaten durur. İki takım şimdi kuşatma
                // yerine çağrılır (§17.12): savaşa yetişen girer.
                MusterSiege(winner, resultT, t);
                At(resultT, () => RunSiege(winner, (int)(resultT / 60) + 1, resultT));
                break;
            default:
                TakePostFightTower(winner, objective, t);
                break;
        }
    }

    // Eski savaş sonrası itişin kulesi (MatchRun.Towers.cs SchedulePostFightPush ile aynı koridor ve metin).
    private void TakePostFightTower(TeamSide winner, Objective objective, double t)
    {
        if (PushLane(winner, objective) is { } target)
            TakeTowerOnFoot(winner, target, t, $"{winner.DisplayName()} savaşın ardından {LaneName(target)} koridorda", scored: false,
                AliveAt(winner, t));
    }

    // Zar sırası: her kaçan için yakalandı mı (takım sırasıyla), yakalandıysa katil; hiçbiri yakalanmadıysa ters döndü mü,
    // döndüyse kurban ve katil. Zarlar kovalama anında; kill'ler 1,5 sn arayla kendi saniyelerinde (arada ölen olursa düşer).
    private void PlayChase(TeamSide winner, double t)
    {
        var loser = winner.Opponent();
        var chasers = AliveAt(winner, t);
        var prey = AliveAt(loser, t);
        if (chasers.Count == 0 || prey.Count == 0)
            return;

        var chance = Probability.Clamp(ChaseBaseChance + ChaseChancePerPlayer * (chasers.Count - prey.Count));
        var caught = 0;
        foreach (var victim in prey)
        {
            if (ObjectiveRng.NextDouble() >= chance)
                continue;

            var killer = chasers[Pick([.. chasers.Select(c => KillerWeights[_slotOf[c.Id]])], ObjectiveRng.NextDouble())];
            ScheduleChaseKill(winner, killer, victim, chasers, t + caught * KillInterval,
                $"Kaçan {victim.Name} ormanda yakalandı, kill {killer.Name} aldı");
            caught++;
        }

        if (caught > 0 || ObjectiveRng.NextDouble() >= ChaseTurnChance)
            return;

        var turnedVictim = chasers[Pick([.. chasers.Select(c => VictimWeights[_slotOf[c.Id]])], ObjectiveRng.NextDouble())];
        var turnedKiller = prey[Pick([.. prey.Select(c => KillerWeights[_slotOf[c.Id]])], ObjectiveRng.NextDouble())];
        ScheduleChaseKill(loser, turnedKiller, turnedVictim, prey, t,
            $"Kovalama ters döndü: {turnedVictim.Name} düştü, kill {turnedKiller.Name} aldı");
    }

    // Kovalamanın kill'i kendi saniyesinde; katil ya da kurban o ana kadar öldüyse düşer. Asist: katilin yaşayan takım
    // arkadaşları (kovalamaya katılanlardan).
    private void ScheduleChaseKill(TeamSide side, ChampionProfile killer, ChampionProfile victim, IReadOnlyList<ChampionProfile> team,
        double killT, string text) =>
        At(killT, () =>
        {
            if (!_deaths.IsAlive(killer, killT) || !_deaths.IsAlive(victim, killT))
                return;
            Kill(side, killer, victim, killT, text, assists: team.Where(c => c != killer && _deaths.IsAlive(c, killT)).ToList());
        });

    // Ace'de seçmeyenin cevabı: Hızlı bitir planı bitirir, diğerleri reset (eski kural).
    private DecisionOption AceCall(TeamSide side) =>
        Tactics(side).Plan == GamePlan.FastFinish ? DecisionOption.Finish : DecisionOption.Reset;
}
