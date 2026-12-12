using LolDraft.Engine.Events;

namespace LolDraft.Engine.Tests;

/// <summary>Konumlu yakalanma, ormanda savaş ve arkadan kapatma (DESIGN.md §4.11 D).</summary>
public sealed class LocatedCatchTests
{
    private const int MatchCount = 300;

    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();

    [Fact]
    public void Yakalanmanin_yeri_kurbanin_yalniz_olup_olmamasina_gore()
    {
        var (lane, jungle, fights, jungleFights) = (0, 0, 0, 0);
        foreach (var (input, events) in Matches())
        {
            // Objektif öncesi pusunun yeri kurbanın yolunda (CatchTests'te); burada sıradan yakalanma.
            foreach (var c in events.OfType<CatchEvent>().Where(c => !TestEvents.IsAmbush(events, c)))
            {
                var preySide = c.Side == TeamSide.Blue ? TeamSide.Red : TeamSide.Blue;
                Assert.True((c.Lane is null) != (c.Jungle is null), "yer ya koridor ya orman");
                if (c.Lane is { } l)
                {
                    // Koridorda yakalanan, orada takım arkadaşlarıyla duruyordu.
                    // Yer karar anında seçilir (olay buluşmada, Lead kadar sonra; §17.12).
                    var mates = TestEvents.PostedIn(events, preySide == TeamSide.Blue ? input.Blue : input.Red, preySide, l, c.T - c.Lead);
                    Assert.Contains(mates, m => m.Id != c.VictimId);
                    lane++;
                }
                else
                {
                    // Ormanda: avcının ormanı, o yarının istila kampı.
                    Assert.Equal(c.Side, c.Jungle);
                    Assert.True(c.Camp is JungleCamp.Wolves or JungleCamp.Raptors, $"{c.Camp}");
                    jungle++;
                }

                if (c.HelperIds.Count > 0)
                {
                    fights++;
                    if (c.Jungle is not null)
                        jungleFights++;
                    Assert.NotEqual("", c.Text);
                    Assert.InRange(c.Probability!.Value, 0.1 - 1e-9, 0.9 + 1e-9);
                    // Yardım geç gelir (§8.51): kurban yine düşer; savaşın tek kill'i avcılarla yardımcılar arasında.
                    Assert.Contains(events.OfType<KillEvent>(), k => k.T == c.T && k.VictimId == c.VictimId && k.Text.Contains("yakalandı"));
                    string[] parts = [.. c.HunterIds, .. c.HelperIds];
                    var fightKills = events.OfType<KillEvent>().Where(k => k.T > c.T && k.T <= c.T + 4 && k.Text.Contains("karakterini") && k.Text.Contains("indirdi")).ToList();
                    Assert.True(fightKills.Count <= 1, $"{fightKills.Count} savaş kill'i");
                    foreach (var k in fightKills)
                    {
                        Assert.Contains(k.KillerId, parts);
                        Assert.Contains(k.VictimId, parts);
                    }
                }
                else
                {
                    Assert.Equal("", c.Text);
                    Assert.Null(c.Probability);
                }
            }
        }

        Assert.True(lane > 0 && jungle > 0, $"koridor {lane}, orman {jungle}");
        Assert.True(jungleFights > 0, $"ormanda savaş yok ({fights} savaş)");
    }

    // Yan koridorda tek başına duran (1-4'ün splitçisi) yakalanırsa rakip ormanında yakalanır.
    [Fact]
    public void Yalniz_yan_koridorcu_rakip_ormaninda_yakalanir()
    {
        var count = 0;
        foreach (var (input, events) in Matches())
        {
            foreach (var c in events.OfType<CatchEvent>().Where(c => !TestEvents.IsAmbush(events, c) && c.T >= 13 * 60))
            {
                var preySide = c.Side == TeamSide.Blue ? TeamSide.Red : TeamSide.Blue;
                var team = preySide == TeamSide.Blue ? input.Blue : input.Red;
                var posts = TestEvents.PostsAt(events, preySide, c.T - c.Lead);
                var slot = team.Champions.ToList().FindIndex(x => x.Id == c.VictimId);
                if (posts[slot] is not { } post || posts.Where((p, i) => i != slot && p == post).Any())
                    continue;

                Assert.NotNull(c.Jungle);
                count++;
            }
        }

        Assert.True(count > 0);
    }

    [Fact]
    public void Arkadan_kapatma_14_dakikadan_sonra_ve_cukurun_obur_ucundan()
    {
        var (flanks, openers) = (0, 0);
        foreach (var (input, events) in Matches())
        {
            foreach (var f in events.OfType<FlankEvent>())
            {
                Assert.True(f.T >= 13 * 60, "arkadan kapatma 14. dakikadan önce yok");
                Assert.NotEqual(Objective.FinalFight, f.Objective);
                Assert.InRange(f.FlankerIds.Count, 1, 2);
                var far = f.Objective is Objective.Dragon or Objective.Elder ? Lane.Top : Lane.Bot;
                var team = f.Side == TeamSide.Blue ? input.Blue : input.Red;
                var posted = TestEvents.PostedIn(events, team, f.Side, far, f.T).Select(c => c.Id);
                Assert.All(f.FlankerIds, id => Assert.Contains(id, posted));
                flanks++;

                // Takımı kazandıysa savaşı arkadan gelen açar: kill'ler onun varışında başlar (savaştan en az 2 sn sonra,
                // en geç 25 sn; §17.12), kazananın ilk savaş kill'i onun.
                var objective = events.OfType<ObjectiveEvent>().Single(o => o.T == f.T);
                var opener = events.OfType<KillEvent>()
                    .FirstOrDefault(k => k.Text.Contains("arkadan dolandı") && f.FlankerIds.Contains(k.KillerId) && k.T >= f.T && k.T <= f.T + 30);
                if (opener is not null)
                {
                    Assert.Equal(f.Side, objective.Side);
                    Assert.InRange(opener.T, f.T + 2, f.T + 27);
                    var firstWin = events.OfType<KillEvent>().First(k => k.Side == f.Side && k.Lane is null && k.T >= f.T + 2 && k.T <= f.T + 30);
                    Assert.Equal(opener, firstWin);
                    openers++;
                }
            }
        }

        Assert.True(flanks > 0 && openers > 0, $"arkadan gelen {flanks}, açılış kill'i {openers}");
    }

    private IEnumerable<(MatchInput Input, IReadOnlyList<MatchEvent> Events)> Matches()
    {
        for (uint seed = 0; seed < MatchCount; seed++)
        {
            foreach (var input in (MatchInput[])[TestTeams.Match(seed), TestTeams.Split(seed)])
                yield return (input, _simulator.Simulate(input).Events);
        }
    }
}
