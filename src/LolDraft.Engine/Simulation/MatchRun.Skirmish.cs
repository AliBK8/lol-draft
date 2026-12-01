using LolDraft.Engine.Events;
using LolDraft.Engine.Randomness;

namespace LolDraft.Engine.Simulation;

/// <summary>Nehir çatışması (DESIGN.md §4.5): dakika aralıklarında, iki taraf ayrı ayrı 1-3 kişiyle.</summary>
internal sealed partial class MatchRun
{
    private const double SkirmishChance = 0.75;
    private const int SkirmishMaxSide = 3;
    private const double SkirmishDivisor = 6;
    private const double SkirmishValue = 3;
    private const int SkirmishMaxKills = 2;
    private const int SkirmishMoveLead = 14;
    private const int SkirmishMoveTail = 4;

    // Çatışma aralıkları (dk, dahil). Her aralıkta en fazla bir çatışma.
    private static readonly (int From, int To)[] SkirmishWindows = [(7, 9), (12, 14), (17, 19), (25, 27)];

    // Aralığın başında seçilen çatışma dakikaları.
    private readonly HashSet<int> _skirmishMinutes = [];

    // Kimin çatışmaya geleceği: nehre en yakın roller önce (ormancı, support, mid, adc, top).
    private static ChampionProfile[] SkirmishPriority(TeamDraft team) =>
        [team.Jungle, team.Support, team.Mid, team.Bot, team.Top];

    // Aralığın ilk dakikasında: olacak mı (%75), olacaksa aralıktaki hangi dakika (eşit ihtimal).
    // Çatışma dakikasında: iki tarafın kişi sayısı (ayrı ayrı 1-3) ve saniye (15-30. sn) seçilir, çözüme kaydolur.
    private void ScheduleSkirmish(int minute)
    {
        foreach (var (from, to) in SkirmishWindows)
        {
            if (minute == from && SkirmishRng.NextDouble() < SkirmishChance)
                _skirmishMinutes.Add(from + SkirmishRng.NextIndex(to - from + 1));
        }

        if (!_skirmishMinutes.Contains(minute))
            return;

        var blueSize = 1 + SkirmishRng.NextIndex(SkirmishMaxSide);
        var redSize = 1 + SkirmishRng.NextIndex(SkirmishMaxSide);
        var t = (minute - 1) * 60 + 15 + SkirmishRng.NextDouble() * 15;
        At(t, () => PlaySkirmish(minute, blueSize, redSize, t));
    }

    // Konumlu simülasyon (§17.12): nehre ancak yakındaki gelir. Her taraftan öncelik sırasıyla boşta (evinde, ormanında),
    // yaşayan ve nehre en fazla 20 sn uzak ilk N kişi yola çıkar; bir taraftan kimse gelemiyorsa çatışma yok. Çatışma son
    // gelen varınca çözülür. Örnek: bot nehri, Mavi 2 (ormancı 9 sn, support 7 sn), Kırmızı 1 (ormancı 14 sn): 14 sn sonra.
    private const double SkirmishReachSeconds = 20;

    private void PlaySkirmish(int minute, int blueSize, int redSize, double t)
    {
        var river = SkirmishRng.NextDouble() < 0.5 ? RiverSide.Top : RiverSide.Bottom;
        var node = Node(river == RiverSide.Top ? "river-top" : "river-bot");
        List<ChampionProfile> Near(TeamDraft team, int size) => [.. SkirmishPriority(team)
            .Where(c => _deaths.IsAlive(c, t) && _world.ModeAt(c.Id, t) == Movement.Mode.Idle
                        && _world.SecondsTo(c.Id, t, node) <= SkirmishReachSeconds)
            .Take(size)];
        var blue = Near(_blue, blueSize);
        var red = Near(_red, redSize);
        if (blue.Count == 0 || red.Count == 0)
            return;

        var fightT = t + blue.Concat(red).Max(c => _world.SecondsTo(c.Id, t, node));
        foreach (var c in blue.Concat(red))
            _world.Send(c.Id, t, node, fightT + SkirmishMoveTail);
        AtAnyTime(fightT, () => ResolveSkirmish(minute, blue, red, river, fightT, fightT - t));
    }

    private void ResolveSkirmish(int minute, List<ChampionProfile> blue, List<ChampionProfile> red, RiverSide river, double t, double walked)
    {
        blue = [.. blue.Where(c => _deaths.IsAlive(c, t))];
        red = [.. red.Where(c => _deaths.IsAlive(c, t))];
        if (blue.Count == 0 || red.Count == 0)
            return;

        // Çatışma ihtimali (DESIGN.md §16.7):
        //   d      = ΣG_eff_Mavi − ΣG_eff_Kırmızı + K7 (gelenlerin pick farkı, ±3)
        //   p_Mavi = clamp(1 / (1 + e^(−d/6)))
        // Bölen 6 (takım savaşında 15): az kişide güç farkı daha belirleyici. Kişi sayısı farkı doğrudan ΣG_eff'e
        // yansır: herkes G=6 iken 1v3'te fark −12 → ~%12 (kalabalığa yakalanmak). Altın üstünlüğü G_eff'in içinde.
        var rules = TeamRules.Effects(FightKind.Skirmish, blue, red, minute, c => EffectivePower(c, minute, t));
        var d = EffectivePower(blue, minute, t) - EffectivePower(red, minute, t) + rules.Sum(e => e.Signed);
        // Erken baskı planı: 15. dk'dan önce çatışmada +3 (uyumla ölçekli; Tactics.cs). Sıfırsa eklenmez.
        var plan = Tactics(TeamSide.Blue).EarlySkirmishBonus(minute) - Tactics(TeamSide.Red).EarlySkirmishBonus(minute);
        if (plan != 0)
            d += plan;
        ReportFightRules(rules, RuleContext.Skirmish, d, rules.Sum(e => e.Signed), SkirmishDivisor);
        var blueProbability = Probability.Clamp(Probability.Logistic(d / SkirmishDivisor));
        var winner = SkirmishRng.NextDouble() < blueProbability ? TeamSide.Blue : TeamSide.Red;
        var winnerProbability = winner == TeamSide.Blue ? blueProbability : 1 - blueProbability;
        _scores.Add(ScoreCategory.Skirmish, winner.Sign() * SkirmishValue);
        // Çatışmaya gelenler koridorlarında değil (dünyada yoldalar): koridorları kule fırsatına açılır.
        string[] parts = [.. blue.Select(c => c.Id), .. red.Select(c => c.Id)];
        _events.Add(new MoveEvent(t, "", parts, Lane: null, river, (int)Math.Ceiling(walked), SkirmishMoveTail));
        _events.Add(new SkirmishEvent(t, $"Nehirde {blue.Count}v{red.Count} çatışma, {winner.DisplayName()} kazandı",
            winner, winnerProbability, river, blue.Count, red.Count));

        // Kaybedenlerden 1-2 kill (kaybeden tek kişiyse 1). Kill'ler 1.5 sn arayla t+1'den başlar.
        var winners = winner == TeamSide.Blue ? blue : red;
        var losers = winner == TeamSide.Blue ? red : blue;
        var killCount = 1 + SkirmishRng.NextIndex(Math.Min(SkirmishMaxKills, losers.Count));
        ScheduleKills(SkirmishRng, winner, winners, losers, killCount, t + 1,
            (killer, victim) => $"{killer.Name}, {victim.Name} karakterini nehirde yakaladı");
    }
}
