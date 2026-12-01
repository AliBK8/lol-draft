using LolDraft.Engine.Events;

namespace LolDraft.Engine.Tests;

/// <summary>Objektif kuralları (DESIGN.md §4.5 Objektifler): ejder ritmi, ejder ruhu, Elder.</summary>
public sealed class ObjectiveTests
{
    private const int MatchCount = 1000;

    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();

    [Fact]
    public void Herald_ve_son_savas_sabit_dakikalarda_objektifler_30_saniyede()
    {
        foreach (var objective in Results().SelectMany(r => r.Events.OfType<ObjectiveEvent>()))
        {
            // Sayı üstünlüğüyle başlanan Baron (§8.63): 42. saniyede çağrı, savaş 15 sn sonra (konumlu simülasyon, §17.12);
            // diğer her objektif 30. saniyede.
            Assert.Equal(objective.Text.Contains("sayı üstünlüğüyle") ? 57 : 30, objective.T % 60);
            Assert.InRange(objective.Probability, 0.1 - 1e-9, 0.9 + 1e-9);
            if (objective.Objective == Objective.Herald) Assert.Equal(14, Minute(objective));
            if (objective.Objective == Objective.FinalFight) Assert.Equal(35, Minute(objective));
        }
    }

    // Baron'un zamanı (§8.63): maçta en fazla bir Baron, 21. dakikadan (20:00 doğar) sonra ve son savaştan önce; geç oyun
    // kararının dakikasında (25.) sadece sayı üstünlüğüyle. 26. dakikadan sonra kesin savaş: 29. dakikaya kadar süren
    // maçta Baron alınmıştır (26-27. dakika objektifliyse bir sonraki boş dakika).
    [Fact]
    public void Baron_20_dakikadan_sonra_bir_kez_ve_26_dakikaya_kadar_kesin()
    {
        var (barons, openings) = (0, 0);
        foreach (var result in Results())
        {
            var all = result.Events.OfType<ObjectiveEvent>().Where(o => o.Objective == Objective.Baron).ToList();
            Assert.True(all.Count <= 1, $"{all.Count} Baron");
            if (all.FirstOrDefault() is not { } baron)
            {
                Assert.True(result.End.Minute < 29, $"{result.End.Minute}. dakikada biten maçta Baron yok");
                continue;
            }

            barons++;
            Assert.InRange(Minute(baron), 21, 34);
            if (baron.T % 60 == 57)
                openings++;
            else if (Minute(baron) == 25)
                Assert.Fail("geç oyun kararının dakikasında Baron savaşı");
        }

        Assert.True(barons > 0 && openings > 0, $"Baron {barons}, sayı üstünlüğüyle {openings}");
    }

    [Fact]
    public void Ejder_6_dakikada_baslar_5_dakika_arayla_gelir_ve_ruhla_durur()
    {
        foreach (var events in Results().Select(r => r.Events))
        {
            var dragons = events.OfType<ObjectiveEvent>().Where(o => o.Objective == Objective.Dragon).ToList();
            var soul = events.OfType<DragonSoulEvent>().SingleOrDefault();

            Assert.Equal(Enumerable.Range(0, dragons.Count).Select(i => 6 + 5 * i), dragons.Select(Minute));
            Assert.InRange(dragons.Count, 1, 7);

            // Ruh: 4. ejderi alan takım; ruhtan sonra ejder yok.
            var blue = 0;
            var red = 0;
            foreach (var dragon in dragons)
            {
                Assert.True(blue < 4 && red < 4, "ruh alındıktan sonra ejder doğmamalı");
                if (dragon.Side == TeamSide.Blue) blue++; else red++;
            }

            if (blue == 4 || red == 4)
            {
                Assert.NotNull(soul);
                Assert.Equal(dragons[^1].T, soul.T);
                Assert.Equal(dragons[^1].Side, soul.Side);
            }
            else
            {
                Assert.Null(soul);
            }
        }
    }

    [Fact]
    public void Elder_sadece_ruhtan_sonra_6_dakika_arayla()
    {
        var elders = 0;
        foreach (var events in Results().Select(r => r.Events))
        {
            var soul = events.OfType<DragonSoulEvent>().SingleOrDefault();
            var elderMinutes = events.OfType<ObjectiveEvent>().Where(o => o.Objective == Objective.Elder).Select(Minute).ToList();
            elders += elderMinutes.Count;

            if (soul is null)
            {
                Assert.Empty(elderMinutes);
                continue;
            }

            // İlk Elder ruhtan 6 dk sonra, sonrakiler 6 dk arayla (dolu dakikaya denk gelirse bir dakika kayar).
            var expected = Minute(soul) + 6;
            foreach (var minute in elderMinutes)
            {
                Assert.InRange(minute, expected, expected + 1);
                expected = minute + 6;
            }
        }

        Assert.True(elders > 0);
    }

    [Theory]
    [InlineData(Objective.Dragon, 2)]
    [InlineData(Objective.Herald, 3)]
    [InlineData(Objective.Baron, 3)]
    [InlineData(Objective.Elder, 3)]
    public void Objektif_savasini_kazanan_en_fazla_max_kill_alir(Objective objective, int maxKills)
    {
        var (fights, traded, turned) = (0, 0, 0);
        foreach (var events in Results().Select(r => r.Events))
        {
            foreach (var fight in events.OfType<ObjectiveEvent>().Where(o => o.Objective == objective && o.Contested))
            {
                // Mini savaş (MatchRun.Teamfight.cs): kill'ler koridorsuz, "Takım savaşında" ya da "arkadan dolandı",
                // t+2, t+3.5, t+5... saniyelerinde; savaşa geç varan (§17.12) yüzünden varış anına ertelenebilir (en geç
                // savaştan 25 sn sonra). Kurbanlar arada öldüyse kill düşebilir.
                var kills = events.OfType<KillEvent>()
                    .Where(k => k.Lane is null && k.T >= fight.T + 2 && k.T <= fight.T + 25 + 1.5 * (2 * maxKills - 2)
                                && (k.Text.Contains("Takım savaşında") || k.Text.Contains("arkadan dolandı")))
                    .ToList();
                var won = kills.Count(k => k.Side == fight.Side);
                var lost = kills.Count - won;

                // Kazanan en fazla max kill alır; kaybeden de kill alabilir ama kazanandan az (planlanan kill düşerse eşit).
                Assert.InRange(won, 0, maxKills);
                Assert.True(lost <= Math.Max(0, won), $"{fight.T}: kazanan {won}, kaybeden {lost}");
                fights++;
                if (lost > 0)
                    traded++;
                if (kills.Count > 0 && kills[0].Side != fight.Side)
                    turned++;
            }
        }

        // Takas ve dönen savaş olur (ejderde kazanan en fazla 2 kill: kaybeden en fazla 1).
        Assert.True(traded > fights / 10 && turned > 0, $"{fights} savaş, takas {traded}, dönen {turned}");
    }

    [Fact]
    public void Ejder_puani_ruh_dahil_dokumle_tutarli()
    {
        foreach (var result in Results())
        {
            // Ejder 4 puan, ruh +6 (geri dönüş çarpanı yok; geri dönüş ödülle olur).
            var dragons = result.Events.OfType<ObjectiveEvent>()
                .Where(o => o.Objective == Objective.Dragon)
                .Sum(o => o.Side.Sign() * 4.0);
            var soul = result.Events.OfType<DragonSoulEvent>().Sum(s => s.Side.Sign() * 6.0);

            Assert.Equal(dragons + soul, result.Breakdown[ScoreCategory.Dragon], 9);
        }
    }

    private static int Minute(MatchEvent e) => (int)(e.T / 60) + 1;

    private IEnumerable<MatchResult> Results()
    {
        for (uint seed = 0; seed < MatchCount; seed++)
            yield return _simulator.Simulate(TestTeams.Match(seed));
    }
}
