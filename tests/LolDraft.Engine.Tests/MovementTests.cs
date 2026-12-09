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

    // --- Kule kuralı (MapGraph): ayaktaki rakip kule geçiş yolu değil ---

    [Fact]
    public void Ayaktaki_rakip_kulenin_dibinden_gecilmez_kule_dusunce_yol_acilir()
    {
        // Mavi mid'den kırmızı kurtlara: kulesiz kısa yol kırmızı mid dış kulesinin dibinden (eski davranış).
        var (from, to, tower) = (Graph["mid-center"].Index, Graph["red-wolves"].Index, Graph["red-mid-0"].Index);
        Assert.Contains(tower, Graph.Route(TeamSide.Blue, from, to, MapGraph.NoTowers));

        // Kule ayaktayken nehirden dolanır, birkaç saniye uzun.
        var standing = Graph.Route(TeamSide.Blue, from, to, MapGraph.AllTowers);
        Assert.DoesNotContain(tower, standing);
        var extra = Graph.Seconds(TeamSide.Blue, from, to, MapGraph.AllTowers) - Graph.Seconds(TeamSide.Blue, from, to, MapGraph.NoTowers);
        Assert.InRange(extra, 0.1, 10);

        // Kule düşünce eski yol açılır.
        var fallen = MapGraph.AllTowers & ~(1 << MapGraph.TowerBit("mid", 0));
        Assert.Contains(tower, Graph.Route(TeamSide.Blue, from, to, fallen));
    }

    [Fact]
    public void Ayaktaki_rakip_kuleye_saldiri_icin_varilir()
    {
        var route = Graph.Route(TeamSide.Blue, Graph["mid-center"].Index, Graph["red-mid-0"].Index, MapGraph.AllTowers);
        Assert.Equal("red-mid-0", Graph.Nodes[route[^1]].Id);
        Assert.InRange(Graph.Seconds(TeamSide.Blue, Graph["mid-center"].Index, Graph["red-mid-0"].Index, MapGraph.AllTowers), 1, 10);
    }

    [Fact]
    public void Butun_kuleler_ayaktayken_hicbir_yol_rakip_kulenin_icinden_ya_da_menzilinden_gecmez()
    {
        // Kuralla yolu olmayan çift kulesiz tabloya düşerdi (güvenlik): grafikte böyle çift yok.
        foreach (var side in (TeamSide[])[TeamSide.Blue, TeamSide.Red])
        {
            for (var a = 0; a < Graph.Nodes.Count; a++)
            {
                for (var b = 0; b < Graph.Nodes.Count; b++)
                {
                    var route = Graph.Route(side, a, b, MapGraph.AllTowers);
                    for (var k = 1; k < route.Count; k++)
                    {
                        Assert.False(k < route.Count - 1 && IsTower(route[k], side.Opponent()), $"{side}: {Graph.Nodes[a].Id} → {Graph.Nodes[b].Id} {Graph.Nodes[route[k]].Id} içinden");
                        var edge = Graph.Edges[Graph.EdgeBetween(route[k - 1], route[k])];
                        Assert.False(edge.Towers.Any(t => IsTower(t, side.Opponent())), $"{side}: {Graph.Nodes[a].Id} → {Graph.Nodes[b].Id} menzilden");
                    }
                }
            }
        }
    }

    [Fact]
    public void Macta_yuruyus_ayaktaki_rakip_kulenin_menzilinden_gecmez()
    {
        // Her adımın başında rakibin ayaktaki kuleleri (yürüyüşün planlandığı an daha erken: o an daha çok kule ayaktaydı,
        // kural daha sıkıydı). Kulenin içinden geçiş grafik testinde; burada kuleye varış anında yeni emir (kuleden dönüş,
        // izinli) ile ayırt edilemez.
        var (steps, inRange) = (0, 0);
        for (uint seed = 0; seed < 30; seed++)
        {
            var input = TestTeams.Match(seed);
            var result = MatchEngine.CreateSimulator().Simulate(input);
            var towers = result.Events.OfType<TowerEvent>().ToList();
            foreach (var (id, track) in result.Tracks)
            {
                var side = input.Blue.Champions.Any(c => c.Id == id) ? TeamSide.Blue : TeamSide.Red;
                foreach (var step in track.Where(s => s.From != s.To))
                {
                    steps++;
                    var fallen = towers.Where(e => e.Side == side && e.T <= step.T0)
                        .Select(e => $"{(side == TeamSide.Blue ? "red" : "blue")}-{e.Lane.ToString().ToLowerInvariant()}-{e.Tier}").ToHashSet();
                    var edge = Graph.Edges[Graph.EdgeBetween(Graph[step.From].Index, Graph[step.To].Index)];
                    if (edge.Towers.Any(t => IsTower(t, side.Opponent()) && !fallen.Contains(Graph.Nodes[t].Id)))
                        inRange++;
                }
            }
        }

        output.WriteLine($"adım {steps}, ayaktaki rakip kulenin menzilinden geçen {inRange}");
        Assert.Equal(0, inRange);
    }

    private static bool IsTower(int node, TeamSide side) => Graph.Nodes[node].Side == side && Graph.Nodes[node].TowerBit >= 0;

    [Fact]
    public void Iz_kesintisiz_ve_deterministik()
    {
        for (uint seed = 0; seed < 20; seed++)
        {
            var input = TestTeams.Match(seed);
            var result = MatchEngine.CreateSimulator().Simulate(input);
            var tracks = result.Tracks;
            var again = MatchEngine.CreateSimulator().Simulate(input).Tracks;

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
                var tracks = result.Tracks;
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
            var tracks = result.Tracks;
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

    // --- Dünyanın kuralları (World, §17.12): görev, varış, ölüm, ev, ormancı programı ---

    private static readonly MatchInput Teams = TestTeams.Match(1);

    // Sade dünya: herkesin evi koridorunun ortası (ormancı kamp programında), takvimde savaş yok, bütün kuleler ayakta.
    private static World NewWorld(Func<string, int?>? home = null) => new(Graph, Teams.Blue, Teams.Red,
        home ?? (id => id switch
        {
            "renekton" or "kayle" => Graph["top-center"].Index,
            "leblanc" or "kassadin" => Graph["mid-center"].Index,
            "leesin" or "sejuani" => null,
            _ => Graph["bot-center"].Index,
        }), (_, _) => false, _ => MapGraph.AllTowers);

    private static bool At(IReadOnlyDictionary<string, IReadOnlyList<TrackStep>> tracks, string id, double t, string node)
    {
        var n = Graph[node];
        return Distance(TrackMath.PositionAt(Graph, tracks[id], t), (n.X, n.Y)) < 1;
    }

    [Fact]
    public void Gorev_varis_anini_soyler_orada_kalir_sonra_evine_doner()
    {
        var world = NewWorld();
        var pit = Graph["pit-dragon"].Index;
        var arrival = world.Send("draven", 300, pit, 340);
        var tracks = world.Finish(400);

        Assert.InRange(arrival - 300, 5, 25);                       // bot ortasından çukura
        Assert.True(At(tracks, "draven", arrival + 1, "pit-dragon"));
        Assert.True(At(tracks, "draven", 339, "pit-dragon"));
        Assert.True(At(tracks, "draven", 399, "bot-center"));       // evine döndü
    }

    [Fact]
    public void Olen_oldugu_yerde_kalir_doguna_ussunde_belirir_evine_yurur()
    {
        var world = NewWorld();
        world.Send("draven", 300, Graph["river-bot"].Index, 400);
        world.Die("draven", 330, 360);
        Assert.Equal(double.PositiveInfinity, world.SecondsTo("draven", 340, Graph["pit-dragon"].Index));   // ölü: hiçbir yere
        var tracks = world.Finish(420);

        Assert.True(At(tracks, "draven", 329, "river-bot"));
        Assert.True(At(tracks, "draven", 350, "river-bot"));        // ölü, öldüğü yerde
        Assert.True(At(tracks, "draven", 360, "blue-base"));        // doğdu
        Assert.True(At(tracks, "draven", 419, "bot-center"));       // görev ölümle bitti, evine yürüdü
    }

    [Fact]
    public void Ev_degisince_bostaki_yeni_evine_yurur()
    {
        var top = true;
        var world = NewWorld(id => id == "draven" ? Graph[top ? "bot-center" : "mid-center"].Index : null);
        world.Advance(200);
        top = false;
        world.HomeChanged(200);
        var tracks = world.Finish(300);

        Assert.True(At(tracks, "draven", 199, "bot-center"));
        Assert.True(At(tracks, "draven", 299, "mid-center"));
    }

    [Fact]
    public void Ormanci_ilk_turda_alti_kampin_hepsine_ugrar()
    {
        var tracks = NewWorld().Finish(300);
        foreach (var (id, side) in (ValueTuple<string, string>[])[("leesin", "blue"), ("sejuani", "red")])
        {
            var camps = tracks[id].Where(s => s.T1 <= 270 && s.F1 >= 1).Select(s => s.To).Where(n => Graph[n].Kind == "camp").Distinct().ToList();
            Assert.Equal(6, camps.Count);
            Assert.All(camps, c => Assert.StartsWith(side, c));
        }
    }

    [Fact]
    public void Tp_ile_isinlanir_sonra_yurur_bekleme_sayar()
    {
        var world = NewWorld();
        var arrival = world.SendByTeleport("renekton", 600, Graph["river-bot"].Index, Graph["pit-dragon"].Index, 650);
        Assert.False(world.TpReady("renekton", 700));
        Assert.True(world.TpReady("renekton", 600 + World.TpCooldown));
        var walk = Graph.Seconds(TeamSide.Blue, Graph["river-bot"].Index, Graph["pit-dragon"].Index);
        Assert.Equal(600 + World.TpChannel + walk, arrival, 3);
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
