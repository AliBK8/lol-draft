using LolDraft.Engine.Events;
using static LolDraft.Engine.AttackRange;
using static LolDraft.Engine.ChampionClass;

namespace LolDraft.Engine.Tests;

/// <summary>Draft karnesi (DESIGN.md §16.11): etkili kurallar, taşıyıcılar, altın kaynakları.</summary>
public sealed class DraftReportTests
{
    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();

    // Leona + Draven kombosu ikisi de yaşarken her objektif ve son savaşta işler (K13 Mavi +2), Mavi lehine.
    // Savaşa sadece yaşayanlar girer (faz H3): biri ölüyse o savaşta kombo yok; yine de savaşların çoğunda var.
    [Fact]
    public void Kombo_her_objektif_savasinda_sayilir_ve_mavinin_lehine()
    {
        var (allFights, allCombos) = (0, 0);
        for (var seed = 0u; seed < 50; seed++)
        {
            var result = _simulator.Simulate(TestTeams.Match(seed));
            var fights = result.Events.OfType<ObjectiveEvent>().Count();
            var combo = result.Report.Rules
                .Where(r => r.Text == "Kombo: Leona + Draven" && r.Context is RuleContext.Objective or RuleContext.FinalFight)
                .ToList();

            Assert.InRange(combo.Sum(r => r.Count), 0, fights);
            (allFights, allCombos) = (allFights + fights, allCombos + combo.Sum(r => r.Count));
            Assert.All(combo, r => Assert.Equal((TeamSide.Blue, "K13"), (r.Side, r.Rule)));
            // d +2 → kazanma şansı birkaç puan; %10/%90 sınırına yakın savaşta etki küçülür (sıfıra iner).
            Assert.All(combo, r => Assert.InRange(r.Impact, 0, 10));
        }

        Assert.True(allCombos > 0.8 * allFights, $"kombo {allCombos} / {allFights} savaş");
    }

    // Koridor kuralının etkisi altın: eşit draft'ta Mavi üst, Mavi'nin sert counter'ı (tablo: b0 > r0) → K1 Mavi lehine
    // 13 dakika, farm altını farkına pozitif katkı.
    [Fact]
    public void Counter_koridorda_altin_olarak_raporlanir()
    {
        var simulator = MatchEngine.CreateSimulator(new Matchups([new Matchup(ChampionRole.Top, "b0", "r0", 2)]));
        var total = 0.0;
        for (var seed = 0u; seed < 200; seed++)
        {
            var even = TestTeams.Even(seed);
            var blue = new TeamDraft(Champ("b0", Melee), even.Blue.Jungle, even.Blue.Mid, even.Blue.Bot, even.Blue.Support);
            var red = new TeamDraft(Champ("r0", Melee), even.Red.Jungle, even.Red.Mid, even.Red.Bot, even.Red.Support);
            var counter = Assert.Single(simulator.Simulate(new MatchInput(blue, red, even.Seed)).Report.Rules, r => r.Rule == "K1");

            Assert.Equal((TeamSide.Blue, RuleContext.TopLane, 13, "Sert counter: b0 > r0"), (counter.Side, counter.Context, counter.Count, counter.Text));
            total += counter.Impact;
        }

        // Dakikada 0,8 itiş, 13 dk → ölçülen ~510 altın (koridorda olmadığı dilimler ve K2 sönümü hariç).
        Assert.InRange(total / 200, 300, 800);
    }

    [Fact]
    public void Hiper_tasiyicilar_raporlanir()
    {
        var result = _simulator.Simulate(TestTeams.Match(7));

        Assert.Equal(new[] { "kayle", "kassadin", "jinx" }, result.Report.Carries.Select(c => c.ChampionId));
        Assert.All(result.Report.Carries, c =>
        {
            Assert.Equal((TeamSide.Red, result.End.Minute), (c.Side, c.Minute));
            Assert.InRange(c.PotentialShare, 0.05, 1.4);
            Assert.Contains(c.Minute + ". dk", c.Text);
        });
    }

    // Kaynakların toplamı son karedeki takım altınına eşit (başlangıç 2.500 hariç; karede kişi başı aşağı yuvarlama).
    [Fact]
    public void Altin_kaynaklari_takim_altinini_aciklar()
    {
        for (var seed = 0u; seed < 50; seed++)
        {
            var result = _simulator.Simulate(TestTeams.Match(seed));
            var last = result.GoldFrames[^1];
            foreach (var report in (TeamGoldReport[])[result.Report.Blue, result.Report.Red])
            {
                Assert.InRange(report.Total + 2500 - last.TeamGold(report.Side), -1, 6);
                Assert.True(report.Passive > 0 && report.Farm > 0 && report.SupportItem > 0);
            }
        }
    }

    private static ChampionProfile Champ(string id, AttackRange range) =>
        new(id, id, range, Fighter, null, 6, 6, 6, economy: 2, apShare: 0, new ChampionTags(frontline: 2));
}
