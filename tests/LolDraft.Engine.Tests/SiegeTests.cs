using LolDraft.Engine.Events;

namespace LolDraft.Engine.Tests;

/// <summary>Kuşatma, throw ve maç sonu kuralları (DESIGN.md §4.6).</summary>
public sealed class SiegeTests
{
    private const int MatchCount = 1000;

    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();

    [Theory]
    [InlineData(16, 5600)]
    [InlineData(18, 4800)]
    [InlineData(20, 4000)]
    [InlineData(30, 4000)]
    public void Erken_kusatma_daha_buyuk_fark_ister(int minute, double expected)
    {
        Assert.Equal(expected, Simulation.MatchRun.SiegeLeadNeeded(minute), 9);
    }

    [Fact]
    public void Kusatma_16_dakikadan_sonra_objektifsiz_dakikalarin_45_saniyesinde_objektif_oncesi_36()
    {
        var (count, early) = (0, 0);
        foreach (var result in Results())
        {
            var events = result.Events;
            // Kuşatma toplanması: 45. sn'deki SiegeEvent (son savaşın toplanması 55. sn'de). Sonraki dakikada objektif
            // varsa kuşatma erken: 36. sn, objektifin çağrısından (55. sn) önce biter.
            var objectiveMinutes = events.OfType<ObjectiveEvent>().Select(o => (int)(o.T / 60) + 1).ToHashSet();
            foreach (var siege in events.OfType<SiegeEvent>().Where(TestEvents.IsSiegeFight))
            {
                var minute = (int)(siege.T / 60) + 1;
                Assert.True(minute >= 16);
                Assert.DoesNotContain(minute, objectiveMinutes);
                if (siege.T % 60 == 36)
                {
                    // Erken kuşatma maçı bitirdiyse sonraki dakikanın objektifi hiç oynanmaz.
                    Assert.True(objectiveMinutes.Contains(minute + 1) || result.End.Minute == minute, $"{siege.T}: erken kuşatma ama sonraki dakikada objektif yok");
                    early++;
                }
                count++;
            }
        }

        Assert.True(count > 0);
        Assert.True(early > 0);
    }

    // Kuşatma tipleri (§8.61): kapı kuşatması kazanılınca kuşatmanın koridorunda inhibitör düşer (t + 8), bitirme
    // kuşatması Nexus'la biter (t + 8), tutulan kuşatma throw (t + 6). Kuşatmalar arası en az 3 dk; kazanılmış kapı
    // kuşatmasından sonra 2 dk.
    [Fact]
    public void Her_kusatma_inhibitor_Nexus_ya_da_Throw_ile_sonuclanir_ve_arada_bekleme_var()
    {
        var gates = 0;
        foreach (var result in Results())
        {
            var sieges = result.Events.OfType<SiegeEvent>().Where(TestEvents.IsSiegeFight).ToList();
            var previousOpenedGate = false;
            for (var i = 0; i < sieges.Count; i++)
            {
                var siege = sieges[i];
                var outcomes = result.Events.Where(e =>
                    (e is NexusEvent && e.T == siege.T + 8)
                    // İnhibitör yürüyerek (§17.12): saldıranların ilki dibine varınca, kuşatmadan 8-35 sn sonra.
                    || (e is TowerEvent { Tier: 2 } tower && tower.T >= siege.T + 8 && tower.T <= siege.T + 35 && tower.Side == siege.Side
                        && tower.Lane == siege.Lane && tower.Text.Contains("kuşatmayı kazandı"))
                    || (e is ThrowEvent && e.T == siege.T + 6)).ToList();
                // Kuşatma sürerken koridorda kalan biri anlatıcının fırsatıyla inhibitörü önce yıkabilir: o zaman kuşatmanın
                // kendi inhibitörü düşmez (zaten yıkık).
                var narrated = result.Events.OfType<TowerEvent>().Any(e => e.Tier == 2 && e.T >= siege.T && e.T <= siege.T + 35
                    && e.Side == siege.Side && e.Lane == siege.Lane && !e.Text.Contains("kuşatmayı kazandı"));
                Assert.True(outcomes.Count == 1 || (outcomes.Count == 0 && narrated), $"{siege.T}: {outcomes.Count} sonuç");

                if (i > 0)
                {
                    var gap = (int)(siege.T / 60) - (int)(sieges[i - 1].T / 60);
                    Assert.True(gap >= (previousOpenedGate ? 2 : 3), $"kuşatmalar arası {gap} dk");
                }

                // Kapı açan kuşatma (kendi inhibitörü ya da kazanılan kuşatmada anlatıcının önce aldığı).
                previousOpenedGate = outcomes.Count == 0 || outcomes[0] is TowerEvent;
                if (previousOpenedGate)
                    gates++;
            }
        }

        Assert.True(gates > 0);
    }

    // Bitirme kuşatması (Nexus'la biten, t + 8) sadece saldıranın önceden açtığı bir inhibitörü varken; kapıdan sonra
    // durmadan Nexus (t + 14) savunanın en fazla 4'ü ayaktayken (§8.65).
    [Fact]
    public void Nexus_ancak_acik_inhibitorle_ya_da_dagitilan_savunmayla_duser()
    {
        var (finishing, runOn) = (0, 0);
        foreach (var result in Results().Where(r => r.End.Kind == MatchEndKind.Siege))
        {
            var nexus = result.Events.OfType<NexusEvent>().Single();
            var siege = result.Events.OfType<SiegeEvent>().Last(s => TestEvents.IsSiegeFight(s) && s.T < nexus.T);
            var inhibitors = result.Events.OfType<TowerEvent>().Where(e => e.Side == nexus.Side && e.Tier == 2).ToList();
            if (nexus.T == siege.T + 8)
            {
                finishing++;
                Assert.Contains(inhibitors, e => e.T < siege.T);
            }
            else
            {
                runOn++;
                Assert.Equal(siege.T + 14, nexus.T);
                Assert.DoesNotContain(inhibitors, e => e.T < siege.T);
                // Kapıdan Nexus'a ancak inhibitör düştükten sonra (yürüyerek ya da kuşatma sürerken koridorda kalan biri, §17.12).
                Assert.Contains(inhibitors, e => e.T >= siege.T && e.T <= nexus.T);
                var deadDefenders = result.Events.OfType<KillEvent>().Count(k =>
                    k.Side == nexus.Side && k.T < nexus.T && k.Until > nexus.T);
                Assert.True(deadDefenders >= 1, $"{deadDefenders} ölü savunanla Nexus");
            }
        }

        Assert.True(finishing > 0 && runOn > 0, $"bitirme {finishing}, kapıdan Nexus {runOn}");
    }

    // Karşı atak (§8.61): throw'dan 12 sn sonra savunanın kulesi, ancak saldıranlardan en az 2'si ölüyken.
    [Fact]
    public void Throwdan_sonra_karsi_atak_iki_olu_saldiranla()
    {
        var counters = 0;
        foreach (var result in Results())
        {
            foreach (var throwEvent in result.Events.OfType<ThrowEvent>())
            {
                var pushT = throwEvent.T + 12;
                // Karşı atağın kulesi yürüyerek (§17.12): savunanlar 12 sn sonra yola çıkar, kule varınca düşer.
                var counter = result.Events.OfType<TowerEvent>().FirstOrDefault(e =>
                    e.T >= pushT && e.T <= pushT + 60 && e.Side == throwEvent.Side && e.Text.Contains("karşı atak"));
                var deadAttackers = result.Events.OfType<KillEvent>().Count(k =>
                    k.Side == throwEvent.Side && k.T <= pushT && k.Until > pushT);
                if (counter is null)
                    continue;
                counters++;
                Assert.True(deadAttackers >= 2, $"{deadAttackers} ölü saldıranla karşı atak");
            }
        }

        Assert.True(counters > 0);
    }

    [Fact]
    public void Kusatmayla_biten_macin_sonu_tutarli()
    {
        var sieged = Results().Where(r => r.End.Kind == MatchEndKind.Siege).ToList();

        Assert.NotEmpty(sieged);
        Assert.All(sieged, r =>
        {
            var nexus = Assert.IsType<NexusEvent>(r.Events[^1]);
            Assert.Equal(r.End.Winner, nexus.Side);
            Assert.Equal(r.End.Minute, (int)(nexus.T / 60) + 1);
            Assert.NotNull(nexus.Probability);
            Assert.True(r.End.Minute < 35);
        });
    }

    [Fact]
    public void Nexustan_sonra_olay_yok()
    {
        Assert.All(Results(), r =>
        {
            var nexusT = r.Events.OfType<NexusEvent>().Single().T;
            Assert.All(r.Events, e => Assert.True(e.T <= nexusT));
        });
    }

    // Throw sabit puan yazmaz (eskiden +10); savunan kill'leri ödülleriyle alır.
    [Fact]
    public void Throw_puan_yazmaz_savunan_kill_alir()
    {
        var (throws, defended) = (0, 0);
        foreach (var result in Results())
        {
            Assert.Equal(0, result.Breakdown[ScoreCategory.Siege]);
            foreach (var throwEvent in result.Events.OfType<ThrowEvent>())
            {
                throws++;
                var siegeT = throwEvent.T - 6;
                if (result.Events.OfType<KillEvent>().Any(k =>
                        k.Side == throwEvent.Side && k.T >= siegeT + 2 && k.T <= siegeT + 2 + 1.5 * 2))
                    defended++;
            }
        }

        Assert.True(throws > 0);
        Assert.True(defended >= 0.9 * throws, $"{defended}/{throws} throw'da savunan kill aldı");
    }

    // Kuşatmaya giden: bir koridorda dış + iç kuleyi yıkmış ve dakika başında altında önde (fark kuşatma anında ≥ 2.000).
    [Fact]
    public void Kusatmaya_kapiya_dayanan_ve_altinda_onde_olan_gider()
    {
        var (sieges, ahead) = (0, 0);
        foreach (var result in Results())
        {
            foreach (var siege in result.Events.OfType<SiegeEvent>().Where(TestEvents.IsSiegeFight))
            {
                sieges++;
                var towers = result.Events.OfType<TowerEvent>().Where(e => e.Side == siege.Side && e.T < siege.T);
                Assert.Contains(towers.GroupBy(e => e.Lane), lane => lane.Count() >= 2);

                var frame = result.GoldFrames.First(f => f.Minute == (int)(siege.T / 60));
                if (frame.TeamGold(siege.Side) > frame.TeamGold(siege.Side.Opponent()))
                    ahead++;
            }
        }

        Assert.True(sieges > 100, $"Sadece {sieges} kuşatma");
        Assert.True(ahead >= 0.95 * sieges, $"{ahead}/{sieges} kuşatmada saldıran dakika başında önde");
    }

    private IEnumerable<MatchResult> Results()
    {
        for (uint seed = 0; seed < MatchCount; seed++)
            yield return _simulator.Simulate(TestTeams.Match(seed));
    }
}
