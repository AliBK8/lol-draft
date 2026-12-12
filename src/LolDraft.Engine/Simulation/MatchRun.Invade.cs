using LolDraft.Engine.Events;
using LolDraft.Engine.Randomness;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Ormancı istilası (DESIGN.md §4.5 Orman): 4:05-4:40'ta, rakibin yeniden doğan küçük kampına baskın. Rakibin ilk turdan
/// temizlediği küçük kamplar ~2:15 sonra bu aralıkta doğar; gank pencereleriyle (3:xx, 5-6. dk) çakışmaz.
/// Kendi altınını icat etmez: çalınan kamp farm (CS), "ormancı geride" orman akışına tempo (farm kuralı altına çevirir),
/// çatışma kill'leri kill ve ödül kurallarından.
/// </summary>
internal sealed partial class MatchRun
{
    // Dakika 5 = 4:00-4:59; saniye 5-40. Dengeli oyunda maçların %20'sinde (oyun planı ileride artırır, §4.10).
    private const int InvadeMinute = 5;
    private const double InvadeChance = 0.2;
    private const double InvadeMinSecond = 5;
    private const double InvadeSecondSpan = 35;

    // Yanına mid ya da support alma (iki taraf için ayrı zar); rakip ormancının cevap vermesi.
    private const double InvadeHelperChance = 0.5;
    private const double InvadeAnswerChance = 0.6;

    // Çalınan kamp: istilacı ormancıya 4 CS (80 altın). Kazanan 3 dakika orman akışında +1 tempo: kaybeden ormancı
    // farmının %25'ini kaçırır, kazanan yarısını alır (SplitCs). 3 dakikada ~6 CS kayıp, ~3 CS kazanç.
    private const double StolenCampCs = 4;
    private const double InvadeTempo = 1;
    private const int InvadeTempoMinutes = 3;

    private const int InvadeMaxKills = 2;
    private const int InvadeMoveLead = 16;
    private const int InvadeMoveTail = 4;

    // K1 orman counter'ı istilada (2026-12-13, §8.80): kademe başına (Mavi'nin gözünden, ±2) kimin gireceğine güç farkı +1
    // (bölen 4: sert counter ~%62), istila çatışmasına d +1,5 (bölen 6: sert counter ~+%12). Counter ormancı erken
    // düelloyu kazanır, rakibinin ormanına girmeye cesaret eder. Tablosuz motorda kademe 0: bit bit aynı.
    private const double InvadeCounterSide = 1;
    private const double InvadeCounterFight = 1.5;

    private static readonly JungleCamp[] InvadeCamps = [JungleCamp.Raptors, JungleCamp.Wolves, JungleCamp.Krugs];

    // Orman akışına istilanın temposu (+ = Mavi), _invadeTempoUntil dakikasına kadar (dahil).
    private double _invadeTempo;
    private int _invadeTempoUntil;

    private double InvadeTempoAt(int minute) => minute <= _invadeTempoUntil ? _invadeTempo : 0;

    // ScheduleJungle'ın sonunda çağrılır. Zar sırası (dk 5'in başında): istila var mı, (varsa) saniye.
    // İstila planı olan takım varsa istila kesin ("var mı" zarı atılmaz).
    private void ScheduleInvade(int minute, double junglePowerDiff)
    {
        if (minute != InvadeMinute)
            return;
        var forced = Tactics(TeamSide.Blue).Knobs.ForceInvade || Tactics(TeamSide.Red).Knobs.ForceInvade;
        if (!forced && InvadeRng.NextDouble() >= InvadeChance)
            return;

        var t = (minute - 1) * 60 + InvadeMinSecond + InvadeRng.NextDouble() * InvadeSecondSpan;
        At(t, () => PlayInvade(minute, t, junglePowerDiff));
    }

    // Zar sırası: istila eden taraf, kamp, istilacının yardımcısı (gelir mi, kim), (rakip ormancı müsaitse) cevap,
    // (cevap varsa) savunanın yardımcısı ve kazanan; kill sayısı. Kill'ler kendi saniyelerinde.
    private void PlayInvade(int minute, double t, double junglePowerDiff)
    {
        // İstila eden: güçlü erken ormancı daha olası (gank'ı atan tarafla aynı eğri, %10-%90). Tek takım istila
        // planındaysa o takım (zar atılmaz); iki takım da planındaysa zar.
        var tier = JungleTier;
        var sideDiff = tier == 0 ? junglePowerDiff : junglePowerDiff + tier * InvadeCounterSide;
        var blueProbability = Probability.Clamp(Probability.Logistic(sideDiff / GankSideDivisor));
        var (blueForced, redForced) = (Tactics(TeamSide.Blue).Knobs.ForceInvade, Tactics(TeamSide.Red).Knobs.ForceInvade);
        var side = blueForced != redForced
            ? blueForced ? TeamSide.Blue : TeamSide.Red
            : InvadeRng.NextDouble() < blueProbability ? TeamSide.Blue : TeamSide.Red;
        var camp = InvadeCamps[InvadeRng.NextIndex(InvadeCamps.Length)];
        var us = Team(side);
        var them = Team(side.Opponent());

        // İstilacı ormancı ölü ya da meşgulse istila yok.
        if (!IsInLane(us.Jungle, t))
            return;

        List<ChampionProfile> invaders = [us.Jungle, .. InvadeHelper(us, t)];
        var answered = IsInLane(them.Jungle, t) && InvadeRng.NextDouble() < InvadeAnswerChance;
        if (!answered)
        {
            // Cevapsız: kamp çalınır, istilacılar kampa varınca (konumlu simülasyon, §17.12).
            var stealT = Gather(invaders, t, CampNode(side.Opponent(), camp));
            AtAnyTime(stealT, () => StealCamp(minute, side, camp, invaders, stealT));
            return;
        }

        List<ChampionProfile> defenders = [them.Jungle, .. InvadeHelper(them, t)];
        var fightT = Gather([.. invaders, .. defenders], t, CampNode(side.Opponent(), camp));
        AtAnyTime(fightT, () => InvadeFight(minute, side, camp, invaders, defenders, fightT));
    }

    private void StealCamp(int minute, TeamSide side, JungleCamp camp, List<ChampionProfile> invaders, double t)
    {
        invaders = [.. invaders.Where(c => _deaths.IsAlive(c, t))];
        if (invaders.Count == 0)
            return;
        AddFarm(Team(side).Jungle, StolenCampCs);
        SetInvadeTempo(side, minute);
        _events.Add(new InvadeEvent(t,
            $"{Names(invaders)} {Possessive(side.Opponent())} ormanına girdi, {CampAccusative(camp)} çaldı",
            side, camp, [.. invaders.Select(c => c.Id)], [], Stolen: true, Probability: null, InvadeMoveLead, InvadeMoveTail));
    }

    private void InvadeFight(int minute, TeamSide side, JungleCamp camp, List<ChampionProfile> invaders, List<ChampionProfile> defenders, double t)
    {
        invaders = [.. invaders.Where(c => _deaths.IsAlive(c, t))];
        defenders = [.. defenders.Where(c => _deaths.IsAlive(c, t))];
        if (invaders.Count == 0 || defenders.Count == 0)
            return;
        var us = Team(side);


        // Çatışma (nehir çatışmasıyla aynı hesap, DESIGN.md §16.7):
        //   d = ΣG_eff_Mavi − ΣG_eff_Kırmızı + K7 (pick farkı) · p_Mavi = clamp(1 / (1 + e^(−d/6)))
        // Örnek: 2v1'de G=6'lık şampiyonlar → d = ±6 → ~%73 kalabalık taraf.
        var (blue, red) = side == TeamSide.Blue ? (invaders, defenders) : (defenders, invaders);
        var rules = TeamRules.Effects(FightKind.Skirmish, blue, red, minute, c => EffectivePower(c, minute, t));
        var d = EffectivePower(blue, minute, t) - EffectivePower(red, minute, t) + rules.Sum(e => e.Signed);
        // K1 orman counter'ı: kademe × 1,5 (Mavi'nin gözünden). Karnede orman satırı farmdan; burası sadece zar.
        var tier = JungleTier;
        if (tier != 0)
            d += tier * InvadeCounterFight;
        // İstila planı: istila eden takım çatışmada +3 (uyumla ölçekli; Tactics.cs).
        if (Tactics(side).InvadeFightBonus > 0)
            d += side.Sign() * Tactics(side).InvadeFightBonus;
        ReportFightRules(rules, RuleContext.Skirmish, d, rules.Sum(e => e.Signed), SkirmishDivisor);
        var blueWins = Probability.Clamp(Probability.Logistic(d / SkirmishDivisor));
        var winner = InvadeRng.NextDouble() < blueWins ? TeamSide.Blue : TeamSide.Red;
        var invaderProbability = side == TeamSide.Blue ? blueWins : 1 - blueWins;
        var stolen = winner == side;

        if (stolen)
            AddFarm(us.Jungle, StolenCampCs);
        // İstila planıyla püskürtülen istila daha pahalı: rakibin temposu 1 yerine ~2,5, 4 dk (uyumla ölçekli; Tactics.cs).
        var tactics = Tactics(side);
        if (!stolen && tactics.InvadeLossTempo > 0)
            SetInvadeTempo(winner, minute, tactics.InvadeLossTempo, tactics.Knobs.InvadeLossTempoMinutes);
        else
            SetInvadeTempo(winner, minute);

        var text = stolen
            ? $"{Names(invaders)} {Possessive(side.Opponent())} ormanına girdi, {Names(defenders)} yetişti ama "
              + $"{side.DisplayName()} kazandı, {CampAccusative(camp)} çaldı"
            : $"{Names(invaders)} {Possessive(side.Opponent())} ormanına girdi, {Names(defenders)} istilayı püskürttü";
        _events.Add(new InvadeEvent(t, text, side, camp, [.. invaders.Select(c => c.Id)], [.. defenders.Select(c => c.Id)],
            stolen, invaderProbability, InvadeMoveLead, InvadeMoveTail));

        // Kaybedenlerden 1-2 kill (kaybeden tek kişiyse 1). Kill'ler 1,5 sn arayla t+1'den.
        var (winners, losers) = stolen ? (invaders, defenders) : (defenders, invaders);
        var killCount = 1 + InvadeRng.NextIndex(Math.Min(InvadeMaxKills, losers.Count));
        ScheduleKills(InvadeRng, winner, winners, losers, killCount, t + 1,
            (killer, victim) => $"{killer.Name}, {victim.Name} karakterini ormanda yakaladı");
    }

    // Yardımcı: %50 gelir; gelirse mid ya da support (eşit). Zar her durumda atılır (sıra kaymasın); koridorunda değilse
    // (ölü, meşgul) gelmez.
    private IEnumerable<ChampionProfile> InvadeHelper(TeamDraft team, double t)
    {
        var comes = InvadeRng.NextDouble() < InvadeHelperChance;
        var helper = InvadeRng.NextIndex(2) == 0 ? team.Mid : team.Support;
        return comes && IsInLane(helper, t) ? [helper] : [];
    }

    // İki ormancının eşleşme kademesi, Mavi'nin gözünden (+2 Mavi sert counter … −2 Kırmızı sert counter).
    private int JungleTier => _matchups.Tier(ChampionRole.Jungle, _blue.Jungle.Id, _red.Jungle.Id);

    private void SetInvadeTempo(TeamSide winner, int minute, double tempo = InvadeTempo, int minutes = InvadeTempoMinutes)
    {
        _invadeTempo = winner.Sign() * tempo;
        _invadeTempoUntil = minute + minutes;
    }

    private static string Names(IReadOnlyList<ChampionProfile> champions) => string.Join(" ve ", champions.Select(c => c.Name));

    private static string Possessive(TeamSide side) => side == TeamSide.Blue ? "Mavi'nin" : "Kırmızı'nın";

    private static string CampAccusative(JungleCamp camp) => camp switch
    {
        JungleCamp.Raptors => "kuşları",
        JungleCamp.Wolves => "kurtları",
        JungleCamp.Krugs => "kurbağaları",
        _ => throw new ArgumentOutOfRangeException(nameof(camp)),
    };
}
