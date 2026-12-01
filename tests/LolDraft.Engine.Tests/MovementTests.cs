using LolDraft.Engine.Events;
using LolDraft.Engine.Map;
using LolDraft.Engine.Movement;
using Xunit.Abstractions;

namespace LolDraft.Engine.Tests;

/// <summary>
/// Konumlu simülasyon, adım 1-2 (DESIGN.md §17): yürüme grafiği motorda, iz olaylardan. İz sonuca girmez (parmak izi
/// BalancedPlanFingerprintTests'te aynı kalır).
/// </summary>
public sealed class MovementTests(ITestOutputHelper output)
{
    private static readonly MapGraph Graph = MapGraph.Default;

    [Fact]
    public void Grafik_gomulu_dosyadan_okunur()
    {
        Assert.Equal(51, Graph.Nodes.Count);
        Assert.Equal(TeamSide.Blue, Graph["blue-base"].Base);
        Assert.Equal(TeamSide.Blue, Graph["blue-top-0"].Side);
        Assert.Null(Graph["pit-dragon"].Side);
    }

    [Fact]
    public void Kirmizi_bot_koridorundan_Herald_a_mavi_ussten_gecmez()
    {
        // Teşhisteki yol (§17.2): kırmızı ADC mavinin bot dış kulesinin önünden Herald'a mavi üs üzerinden dolanıyordu.
        var from = Graph["blue-bot-0"].Index;
        var to = Graph["pit-baron"].Index;
        var route = Graph.Route(TeamSide.Red, from, to);

        Assert.DoesNotContain(route, n => Graph.Nodes[n].Base == TeamSide.Blue);
        for (var k = 1; k < route.Count; k++)
            Assert.NotEqual(TeamSide.Blue, Graph.Edges[Graph.EdgeBetween(route[k - 1], route[k])].Base);
        Assert.InRange(Graph.Seconds(TeamSide.Red, from, to), 30, 42);
    }

    [Fact]
    public void Kusatmada_rakip_usse_girilir()
    {
        var seconds = Graph.Seconds(TeamSide.Blue, Graph["red-top-1"].Index, Graph["red-base"].Index);
        Assert.InRange(seconds, 1, 40);
    }

    [Fact]
    public void Iz_kesintisiz_ve_deterministik()
    {
        for (uint seed = 0; seed < 20; seed++)
        {
            var input = TestTeams.Match(seed);
            var result = MatchEngine.CreateSimulator().Simulate(input);
            var end = result.Events[^1].T;
            var tracks = MatchEngine.Tracks(input, result.Events, end);
            var again = MatchEngine.Tracks(input, result.Events, end);

            Assert.Equal(10, tracks.Count);
            foreach (var (id, steps) in tracks)
            {
                Assert.Equal(steps, again[id]);
                Assert.Equal(0, steps[0].T0);
                for (var k = 1; k < steps.Count; k++)
                {
                    var (prev, step) = (steps[k - 1], steps[k]);
                    Assert.True(step.T0 >= prev.T1 - 1e-9, $"{id} {k}: geriye giden zaman");
                    Assert.True(step.T1 >= step.T0);
                    if (step.From == step.To)
                        continue; // ışınlanma
                    Assert.True(Graph.EdgeBetween(Graph[step.From].Index, Graph[step.To].Index) >= 0, $"{id}: kenar yok {step.From}-{step.To}");
                    // Yürüyüş bir önceki adımın bittiği yerden başlar (ışınlanmadan sonra ışınlandığı düğümden).
                    var (px, py) = Point(prev, prev.F1);
                    var (sx, sy) = Point(step, step.F0);
                    Assert.True(Math.Abs(px - sx) < 0.5 && Math.Abs(py - sy) < 0.5, $"{id} {k}: sıçrama ({px:0},{py:0}) → ({sx:0},{sy:0}) {step}");
                }
            }
        }
    }

    [Fact]
    public void Rakip_ussun_kenari_sadece_rakip_usse_giderken_ya_da_donerken()
    {
        for (uint seed = 0; seed < 20; seed++)
        {
            foreach (var input in (MatchInput[])[TestTeams.Match(seed), TestTeams.Stomp(seed)])
            {
                var result = MatchEngine.CreateSimulator().Simulate(input);
                var tracks = MatchEngine.Tracks(input, result.Events, result.Events[^1].T);
                foreach (var (id, steps) in tracks)
                {
                    var enemy = input.Blue.Champions.Any(c => c.Id == id) ? TeamSide.Red : TeamSide.Blue;
                    foreach (var step in steps.Where(s => s.From != s.To))
                    {
                        var edge = Graph.Edges[Graph.EdgeBetween(Graph[step.From].Index, Graph[step.To].Index)];
                        if (edge.Base != enemy)
                            continue;
                        // Rakip üs kenarı: yürüyüşün ucu rakip üste ya da inhibitör kulesinde olmalı (kuşatma, dönüş).
                        Assert.True(Siege(enemy, step.From) || Siege(enemy, step.To) || EndsInEnemyBase(steps, step, enemy),
                            $"{id} rakip üsten geçti: {step}");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Teşhis ölçümü (§17.2): olay anında şampiyonlar olay yerinde mi. Bu adımda olaylar konumdan doğmuyor, sayı bilgi
    /// için yazılır (3. adımın başlangıç çizgisi); eşik sadece bariz bozulmayı yakalar.
    /// </summary>
    [Fact]
    public void Olay_aninda_kim_nerede_olcumu()
    {
        var killDistances = new List<double>();
        int towers = 0, towersAlone = 0;
        for (uint seed = 0; seed < 50; seed++)
        {
            var input = TestTeams.Match(seed);
            var result = MatchEngine.CreateSimulator().Simulate(input);
            var tracks = MatchEngine.Tracks(input, result.Events, result.Events[^1].T);
            foreach (var e in result.Events)
            {
                switch (e)
                {
                    case KillEvent k:
                        killDistances.Add(Distance(TrackMath.PositionAt(Graph, tracks[k.KillerId], k.T), TrackMath.PositionAt(Graph, tracks[k.VictimId], k.T - 0.01)));
                        break;
                    case TowerEvent t:
                    {
                        towers++;
                        var team = t.Side == TeamSide.Blue ? input.Blue : input.Red;
                        var tower = Graph[$"{(t.Side == TeamSide.Blue ? "red" : "blue")}-{t.Lane.ToString().ToLowerInvariant()}-{t.Tier}"];
                        if (!team.Champions.Any(c => Distance(TrackMath.PositionAt(Graph, tracks[c.Id], t.T), (tower.X, tower.Y)) < 80))
                            towersAlone++;
                        break;
                    }
                }
            }
        }

        killDistances.Sort();
        var median = killDistances[killDistances.Count / 2];
        var far = killDistances.Count(d => d > 120) / (double)killDistances.Count;
        output.WriteLine($"kill: {killDistances.Count}, katil-kurban medyan {median:0} birim, > 120: %{100 * far:0}");
        output.WriteLine($"kule: {towers}, 80 birim içinde saldıran yok: %{100.0 * towersAlone / towers:0}");
        Assert.True(median < 120, $"kill medyanı {median:0}");
    }

    // --- Kurallar (ekrandan taşındı: eski web positions / layout / jungle / decision testleri, §8.71) ---

    private static readonly MatchInput Teams = TestTeams.Match(1);
    private static readonly string[] Blue = [.. Teams.Blue.Champions.Select(c => c.Id)];
    private static readonly string[] Red = [.. Teams.Red.Champions.Select(c => c.Id)];

    private static IReadOnlyDictionary<string, IReadOnlyList<TrackStep>> TracksOf(params MatchEvent[] events) =>
        MatchEngine.Tracks(Teams, events, events.Length == 0 ? 600 : events.Max(e => e.T) + 60);

    // t anında düğümde mi (düğümün noktasına 1 birim yakın).
    private static bool At(IReadOnlyDictionary<string, IReadOnlyList<TrackStep>> tracks, string id, double t, string node)
    {
        var n = Graph[node];
        return Distance(TrackMath.PositionAt(Graph, tracks[id], t), (n.X, n.Y)) < 1;
    }

    [Fact]
    public void Savasli_objektifte_herkes_cukurda_rakipsizde_sadece_alan_takim()
    {
        var contested = TracksOf(new ObjectiveEvent(600, "", Objective.Dragon, TeamSide.Blue, 0.5));
        Assert.All([.. Blue, .. Red], id => Assert.True(At(contested, id, 600, "pit-dragon"), id));

        // Ejder kararında rakip takasa gitti (§4.10 ②): çukurda sadece alan takım.
        var free = TracksOf(new ObjectiveEvent(600, "", Objective.Dragon, TeamSide.Blue, 1, Contested: false));
        Assert.All(Blue, id => Assert.True(At(free, id, 600, "pit-dragon"), id));
        Assert.All(Red, id => Assert.False(At(free, id, 600, "pit-dragon"), id));
    }

    [Fact]
    public void Olen_oldugu_yerde_kalir_doguna_ussunde_belirir()
    {
        // Draven 5:00'te nehirde (çatışma) öldü, 5:30'da doğar.
        var tracks = TracksOf(
            new MoveEvent(300, "", ["draven", "jinx"], Lane: null, RiverSide.Bottom, 14, 4),
            new KillEvent(300, "", TeamSide.Red, "jinx", "draven", 330, null, 0));
        Assert.True(At(tracks, "draven", 299, "river-bot"));
        Assert.True(At(tracks, "draven", 320, "river-bot"));   // ölü, öldüğü yerde
        Assert.True(At(tracks, "draven", 330, "blue-base"));   // doğdu
    }

    [Fact]
    public void Grup_duzeninde_ormanci_dahil_besi_ayni_koridorun_on_hattinda()
    {
        var tracks = TracksOf(new LayoutEvent(900, "", TeamSide.Blue, MapLayout.Group, [Lane.Top, Lane.Top, Lane.Top, Lane.Top, Lane.Top]));
        Assert.All(Blue, id => Assert.True(At(tracks, id, 950, "top-center"), id));
    }

    [Fact]
    public void Koridorlu_kusatmada_iki_takim_da_savunanin_inhibitor_kulesinde()
    {
        var tracks = TracksOf(new SiegeEvent(1500, "", TeamSide.Blue, Lead: 20, Tail: 4, Lane.Top));
        Assert.All([.. Blue, .. Red], id => Assert.True(At(tracks, id, 1500, "red-top-2"), id));
    }

    [Fact]
    public void Kule_dusunce_on_hat_yikilan_kuleyle_siradaki_arasi()
    {
        // Kırmızı top dış kulesi düştü (§8.60): top laner'lar red-top-f1'de.
        var tracks = TracksOf(new TowerEvent(700, "", TeamSide.Blue, Lane.Top, 0));
        Assert.True(At(tracks, "renekton", 760, "red-top-f1"));
        Assert.True(At(tracks, "kayle", 760, "red-top-f1"));
    }

    [Fact]
    public void Ormanci_ilk_turda_alti_kampin_hepsine_ugrar()
    {
        var tracks = TracksOf();
        foreach (var (id, side) in (ValueTuple<string, string>[])[("leesin", "blue"), ("sejuani", "red")])
        {
            var camps = tracks[id].Where(s => s.T1 <= 270 && s.F1 >= 1).Select(s => s.To).Where(n => Graph[n].Kind == "camp").Distinct().ToList();
            Assert.Equal(6, camps.Count);
            Assert.All(camps, c => Assert.StartsWith(side, c));
        }
    }

    private static bool Siege(TeamSide enemy, string id)
    {
        var node = Graph[id];
        return node.Base == enemy || (node.Side == enemy && node.Kind == "tower" && id.EndsWith("-2", StringComparison.Ordinal));
    }

    // Adımın ait olduğu yürüyüş (ardışık adımlar, araya bekleme girmeden) rakip üste varıyor ya da oradan başlıyor mu.
    private static bool EndsInEnemyBase(IReadOnlyList<TrackStep> steps, TrackStep step, TeamSide enemy)
    {
        var k = steps.ToList().IndexOf(step);
        int a = k, b = k;
        while (a > 0 && steps[a - 1].From != steps[a - 1].To && Math.Abs(steps[a - 1].T1 - steps[a].T0) < 1e-9)
            a--;
        while (b < steps.Count - 1 && steps[b + 1].From != steps[b + 1].To && Math.Abs(steps[b].T1 - steps[b + 1].T0) < 1e-9)
            b++;
        return Siege(enemy, steps[a].From) || Siege(enemy, steps[b].To);
    }

    private static (double X, double Y) Point(TrackStep step, double f)
    {
        var a = Graph[step.From];
        var b = Graph[step.To];
        return (a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
