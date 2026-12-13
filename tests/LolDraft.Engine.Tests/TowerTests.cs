using LolDraft.Engine.Events;
using LolDraft.Engine.Simulation;

namespace LolDraft.Engine.Tests;

/// <summary>Kule = fırsat kuralları: koridorda rakip yokken (ölü ya da meşgul) ya da savaş kazanıldıktan sonra.</summary>
public sealed class TowerTests
{
    private const int MatchCount = 1000;
    private const double PostFightDelay = 12;

    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();
    private readonly TeamDraft _blue = TestTeams.EarlyBlue();
    private readonly TeamDraft _red = TestTeams.ScaleRed();

    [Fact]
    public void Kuleler_sirayla_dis_ic_inhibitor_ve_koridor_basina_en_fazla_3()
    {
        foreach (var events in Matches())
        {
            foreach (var group in events.OfType<TowerEvent>().GroupBy(t => (t.Side, t.Lane)))
                Assert.Equal(Enumerable.Range(0, group.Count()), group.Select(t => t.Tier));
        }
    }

    // Savaş sonrası itiş (konumlu simülasyon, §17.12): kazananlar savaştan 12 sn sonra kuleye yürür, kule varınca düşer.
    // Kuleyi objektifi kazanan alır; ejderden sonra bot, Herald'dan sonra mid.
    [Fact]
    public void Savas_sonrasi_kuleyi_objektifi_kazanan_alir_ve_koridor_kurala_uyar()
    {
        var count = 0;
        foreach (var result in Results())
        {
            var events = result.Events;
            foreach (var tower in events.OfType<TowerEvent>().Where(t => t.Text.Contains("savaşın ardından")))
            {
                var fight = events.OfType<ObjectiveEvent>().Last(o => o.T + PostFightDelay <= tower.T);
                Assert.Equal(fight.Side, tower.Side);
                if (fight.Objective == Objective.Dragon)
                    Assert.Equal(Lane.Bot, tower.Lane);
                if (fight.Objective == Objective.Herald)
                    Assert.Equal(Lane.Mid, tower.Lane);
                count++;
            }
        }

        Assert.True(count > 0);
    }

    // Kule yanında saldıran varken düşer (konumlu simülasyon, §17.12; gerçek oyunda %99, §17.2). Koridor kulesi (anlatıcının
    // fırsatı) 14. dakikadan önce düşmez.
    [Fact]
    public void Kule_yaninda_saldiran_varken_duser_koridor_kulesi_14_dakikadan_sonra()
    {
        var (towers, lane) = (0, 0);
        var graph = Map.MapGraph.Default;
        foreach (var result in Results())
        {
            foreach (var tower in result.Events.OfType<TowerEvent>())
            {
                var defender = tower.Side == TeamSide.Blue ? "red" : "blue";
                var node = graph[$"{defender}-{tower.Lane.ToString().ToLowerInvariant()}-{tower.Tier}"];
                var team = tower.Side == TeamSide.Blue ? _blue : _red;
                var near = team.Champions.Any(c => !TestEvents.IsDead(result.Events, c.Id, tower.T)
                    && Distance(Movement.TrackMath.PositionAt(graph, result.Tracks[c.Id], tower.T), (node.X, node.Y)) < 30);
                Assert.True(near, $"{tower.Text} @{tower.T}: yanında saldıran yok");
                towers++;

                // Anlatıcının kulesi: "Mavi, alt koridorda (sayı üstünlüğüyle) ... yıktı".
                if (tower.Text.StartsWith("Mavi, ") || tower.Text.StartsWith("Kırmızı, "))
                {
                    Assert.True(tower.T >= 13 * 60, "koridor kulesi 14. dakikadan önce düşemez");
                    lane++;
                }
            }
        }

        Assert.True(towers > 100 && lane > 0, $"kule {towers}, koridor kulesi {lane}");
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // Kule baskısı tablosu (DESIGN.md §4.11 C): boş koridor 1 kişi %25, ek kişi +%15 (en fazla %60); savunan varsa
    // fark başına %15 (en fazla %50); eşitlik/azınlık 0; iç ×0,5, inhibitör ×0,35.
    [Theory]
    [InlineData(1, 0, 0, 0.25)]
    [InlineData(3, 0, 0, 0.55)]
    [InlineData(5, 0, 0, 0.6)]
    [InlineData(5, 1, 0, 0.5)]
    [InlineData(2, 1, 0, 0.15)]
    [InlineData(2, 2, 0, 0)]
    [InlineData(1, 3, 0, 0)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(1, 0, 1, 0.125)]
    [InlineData(5, 1, 2, 0.175)]
    public void Kule_ihtimali_kisi_sayisina_ve_kuleye_gore(int ours, int theirs, int tier, double expected) =>
        Assert.Equal(expected, MatchRun.TowerChance(ours, theirs, tier), 9);

    // Koridoru kazanan kuleye basar (§8.81): rakip karşıdayken (eşit ya da üstün sayı) kişi başı 500+ önde %10, 1.500+
    // %20, kule katmanıyla azalır; boş koridorda, azınlıkta ya da 500'ün altında ek yok.
    [Theory]
    [InlineData(1, 1, 0, 2500, 0.20)]
    [InlineData(1, 1, 0, 1500, 0.20)]
    [InlineData(1, 1, 0, 800, 0.10)]
    [InlineData(1, 1, 0, 499, 0)]
    [InlineData(2, 2, 1, 1500, 0.10)]
    [InlineData(2, 1, 0, 600, 0.10)]
    [InlineData(1, 2, 0, 3000, 0)]
    [InlineData(1, 0, 0, 3000, 0)]
    [InlineData(1, 1, 2, 2000, 0.07)]
    public void Koridor_farki_kule_ihtimaline_eklenir(int ours, int theirs, int tier, double lead, double expected) =>
        Assert.Equal(expected, MatchRun.LaneLeadTowerChance(ours, theirs, tier, lead), 9);

    // K6 poke itişi: fırsat kuralının tek istisnası (rakip koridordayken de düşer). Test takımlarında poke'u fazla
    // olan Kırmızı (scale 4, erken 2): poke'la kuleyi sadece o alır, 14. dakikadan önce değil.
    [Fact]
    public void Poke_itisi_sadece_poke_ustun_tarafa_ve_14_dakikadan_sonra()
    {
        var count = 0;
        foreach (var events in Matches())
        {
            foreach (var tower in events.OfType<TowerEvent>().Where(IsPokePush))
            {
                Assert.Equal(TeamSide.Red, tower.Side);
                Assert.True(tower.T >= 13 * 60, "poke itişi 14. dakikadan önce olamaz");
                count++;
            }
        }

        Assert.True(count > 0);
    }

    private static bool IsPokePush(TowerEvent tower) => tower.Text.Contains("poke'la");

    // Kuleyi alan takımdan düzene göre o koridorda duran ve müsait olanlar. Aynı koridora gank atan (Grup'taki ormancı)
    // koridordan ayrılmış sayılmaz: hareket olayı onu yine bu koridora götürür.
    private int Attackers(IReadOnlyList<MatchEvent> events, TowerEvent tower) =>
        TestEvents.PostedIn(events, tower.Side == TeamSide.Blue ? _blue : _red, tower.Side, tower.Lane, tower.T)
            .Count(c => !TestEvents.IsDead(events, c.Id, tower.T) && !AwayFromLane(events, c.Id, tower.Lane, tower.T));

    private static bool AwayFromLane(IReadOnlyList<MatchEvent> events, string id, Lane lane, double t)
    {
        var sameLaneMoves = events.OfType<MoveEvent>().Where(m => m.Lane == lane).Cast<MatchEvent>().ToHashSet();
        return TestEvents.IsAway([.. events.Where(e => !sameLaneMoves.Contains(e))], id, t);
    }

    // Rakip koridorcular: harita düzenine göre (DESIGN.md §4.11) o an o koridorda duran rakipler.
    private IReadOnlyList<ChampionProfile> Rivals(IReadOnlyList<MatchEvent> events, TowerEvent tower)
    {
        var rivalSide = tower.Side == TeamSide.Blue ? TeamSide.Red : TeamSide.Blue;
        return TestEvents.PostedIn(events, rivalSide == TeamSide.Blue ? _blue : _red, rivalSide, tower.Lane, tower.T);
    }

    private IEnumerable<MatchResult> Results()
    {
        for (uint seed = 0; seed < MatchCount; seed++)
            yield return _simulator.Simulate(TestTeams.Match(seed));
    }

    private IEnumerable<IReadOnlyList<MatchEvent>> Matches()
    {
        for (uint seed = 0; seed < MatchCount; seed++)
            yield return _simulator.Simulate(TestTeams.Match(seed)).Events;
    }
}
