using LolDraft.Engine.Events;

namespace LolDraft.Engine.Tests;

/// <summary>Anlatıcı ve sürpriz kuralları (DESIGN.md §4.5, §4.8).</summary>
public sealed class NarratorTests
{
    private const int MatchCount = 500;

    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();

    [Fact]
    public void Plaka_sadece_5_ile_13_dakikalar_arasinda()
    {
        var plates = AllEvents().OfType<PlateEvent>().ToList();

        Assert.NotEmpty(plates);
        Assert.All(plates, p => Assert.InRange(Minute(p), 5, 13));
    }

    [Fact]
    public void Ayni_koridorda_CS_olaylari_arasinda_en_az_4_dakika_var()
    {
        foreach (var events in Matches())
        {
            foreach (var lane in events.OfType<CsEvent>().GroupBy(c => c.Lane))
            {
                var minutes = lane.Select(Minute).ToList();
                Assert.All(minutes.Zip(minutes.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 4));
            }
        }
    }

    [Fact]
    public void Koridor_basina_dakikada_en_fazla_bir_anlatici_olayi()
    {
        foreach (var events in Matches())
        {
            // Konumlu simülasyon (§17.12): kule yürüyerek düşer (kararından birkaç sn sonra, bazen sonraki dakikada), anlatıcının
            // kulesi metninden tanınır. CS ve plaka anında: koridor ve dakika başına en fazla bir anlatıcı olayı.
            var narrated = events
                .Where(e => e is PlateEvent or CsEvent)
                .GroupBy(e => (Lane(e), Minute(e)));
            var towers = events.OfType<TowerEvent>().Where(NarratedTower).GroupBy(e => e.Lane);
            Assert.All(towers, g => Assert.All(g.Zip(g.Skip(1)), pair => Assert.True(pair.Second.T - pair.First.T >= 20, $"{pair.First.T} {pair.Second.T}")));

            Assert.All(narrated, g => Assert.Single(g));
        }
    }

    [Fact]
    public void Anlatici_sadece_koridorda_olani_anlatir()
    {
        var blue = TestTeams.EarlyBlue();
        var red = TestTeams.ScaleRed();

        foreach (var result in Results())
        {
            var events = result.Events;
            // CS ve plaka: koridorun yüzü o an koridorda (izi koridorda, §17.12).
            foreach (var e in events.Where(e => e is CsEvent or PlateEvent))
            {
                var (side, lane) = e is CsEvent c ? (c.Side, c.Lane) : (((PlateEvent)e).Side, ((PlateEvent)e).Lane);
                var lead = TestEvents.LaneChampions(side == TeamSide.Blue ? blue : red, lane)[0];
                Assert.True(TestEvents.InLane(result, lead.Id, e.T), $"{lead.Name} {e.T} sn'de koridorda değil: {e.Text}");
            }

            // Solo kill: katil ve kurban koridorda (kurbanın ölümü bu kill'in kendisi: ölmeden hemen önceki yeri).
            foreach (var kill in events.OfType<KillEvent>().Where(k => k.Text.Contains("koridorda öne çıktı")))
            {
                Assert.True(TestEvents.InLane(result, kill.KillerId, kill.T), kill.Text);
                Assert.True(TestEvents.InLane(result, kill.VictimId, kill.T - 0.001), kill.Text);
            }
        }
    }

    [Fact]
    public void Ezici_draftta_koridorda_solo_kill_olur()
    {
        var soloKills = AllEvents(TestTeams.Stomp).OfType<KillEvent>().Count(k => k.Lane is not null);

        Assert.True(soloKills > 0);
    }

    // Sürpriz kendi ödülünü icat etmez: her biri aynı anda, aynı koridorda sürprizi yapan tarafın kill'idir.
    [Fact]
    public void Surpriz_koridorda_kill_olur_ve_puan_dokumune_yazilir()
    {
        var total = 0;
        for (uint seed = 0; seed < MatchCount; seed++)
        {
            var result = _simulator.Simulate(TestTeams.Match(seed));
            var surprises = result.Events.OfType<SurpriseEvent>().ToList();
            total += surprises.Count;

            foreach (var surprise in surprises)
            {
                Assert.Equal("", surprise.Text);
                Assert.InRange(surprise.Value, 3, 5);
                var kill = Assert.Single(result.Events.OfType<KillEvent>(), k => k.T == surprise.T && k.Text.Contains("Sürpriz: "));
                Assert.Equal(surprise.Side, kill.Side);
                Assert.Equal(surprise.Lane, kill.Lane);
            }

            Assert.Equal(surprises.Sum(s => s.Side.Sign() * s.Value), result.Breakdown[ScoreCategory.Surprise], 9);
        }

        Assert.True(total > 0);
    }

    // Kahraman ya da kurban o an koridorda değilse (ölü, savaşta) sürpriz olmaz.
    [Fact]
    public void Surprizde_kahraman_ve_kurban_koridordadir()
    {
        foreach (var result in Results())
        {
            foreach (var kill in result.Events.OfType<KillEvent>().Where(k => k.Text.Contains("Sürpriz: ")))
            {
                Assert.True(TestEvents.InLane(result, kill.KillerId, kill.T - 0.001), kill.Text);
                Assert.True(TestEvents.InLane(result, kill.VictimId, kill.T - 0.001), kill.Text);
            }
        }
    }

    private IEnumerable<MatchResult> Results(Func<uint, MatchInput>? input = null)
    {
        input ??= TestTeams.Match;
        for (uint seed = 0; seed < MatchCount; seed++)
            yield return _simulator.Simulate(input(seed));
    }

    private IEnumerable<IReadOnlyList<MatchEvent>> Matches(Func<uint, MatchInput>? input = null)
    {
        input ??= TestTeams.Match;
        for (uint seed = 0; seed < MatchCount; seed++)
            yield return _simulator.Simulate(input(seed)).Events;
    }

    private IEnumerable<MatchEvent> AllEvents(Func<uint, MatchInput>? input = null) => Matches(input).SelectMany(e => e);

    private static int Minute(MatchEvent e) => (int)(e.T / 60) + 1;

    // Anlatıcının kulesi (koridor fırsatı, poke itişi); savaş sonrası, kuşatma, karşı atak, split ve takas kuleleri değil.
    private static bool NarratedTower(TowerEvent e) =>
        !(e.Text.Contains("savaşın ardından") || e.Text.Contains("kuşatmayı") || e.Text.Contains("karşı atak")
          || e.Text.Contains("split'te") || e.Text.Contains("takasta") || e.Text.Contains("ardından"));

    private static Lane Lane(MatchEvent e) => e switch
    {
        TowerEvent t => t.Lane,
        PlateEvent p => p.Lane,
        CsEvent c => c.Lane,
        _ => throw new ArgumentOutOfRangeException(nameof(e)),
    };
}

internal static class TeamSideTestExtensions
{
    public static int Sign(this TeamSide side) => side == TeamSide.Blue ? 1 : -1;
}
