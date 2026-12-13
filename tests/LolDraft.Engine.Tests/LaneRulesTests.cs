using LolDraft.Engine.Simulation;
using static LolDraft.Engine.AttackRange;
using static LolDraft.Engine.ChampionClass;

namespace LolDraft.Engine.Tests;

/// <summary>Koridor kuralları K1 (eşleşme, counter; koridor ve orman) ve K2 (tank tamponu) (DESIGN.md §16.8, DENGE.md "Draft'ın ağırlığı").</summary>
public sealed class LaneRulesTests
{
    private static readonly ChampionProfile Jayce = Champ("jayce", Ranged, Fighter, Mage, new ChampionTags(poke: 3, mobility: 2));
    private static readonly ChampionProfile Melee0 = Champ("melee", Melee, Fighter, null, new ChampionTags());
    private static readonly ChampionProfile Renekton = TestTeams.EarlyBlue().Top;   // melee, mob 2
    private static readonly ChampionProfile TankTop = Champ("tank", Melee, Tank, null, new ChampionTags(frontline: 3, engage: 2, mobility: 1));
    private static readonly ChampionProfile Zed = Champ("zed", Melee, Assassin, null, new ChampionTags(pick: 2, dive: 3, mobility: 3));
    private static readonly ChampionProfile Orianna = Champ("orianna", Ranged, Mage, null, new ChampionTags(engage: 1, poke: 2));

    // Örnek tablo: top'ta Jayce melee'yi sert counter'lar, Renekton Jayce'i counter'lar; mid'de Zed Orianna'yı counter'lar;
    // bot'ta adc ve destek ikilileri ayrı.
    private static readonly Matchups Table = new([
        new Matchup(ChampionRole.Top, "jayce", "melee", 2),
        new Matchup(ChampionRole.Top, "renekton", "jayce", 1),
        new Matchup(ChampionRole.Mid, "zed", "orianna", 1),
        new Matchup(ChampionRole.Bot, TestTeams.EarlyBlue().Bot.Id, TestTeams.ScaleRed().Bot.Id, 1),
        new Matchup(ChampionRole.Support, TestTeams.ScaleRed().Support.Id, TestTeams.EarlyBlue().Support.Id, 2),
    ]);

    // K1
    [Theory]
    [InlineData(5, 0.8)]     // sert counter
    [InlineData(13, 0.8)]
    [InlineData(14, 0.0)]    // lane fazı bitti
    public void Sert_counter_lane_fazinda_baski_kurar(int minute, double expected)
    {
        Assert.Equal(expected, Sum(Lane.Top, [Jayce], [Melee0], minute), 9);
        Assert.Equal(-expected, Sum(Lane.Top, [Melee0], [Jayce], minute), 9);
    }

    [Fact]
    public void Counter_sert_counterin_yarisi()
    {
        Assert.Equal(-0.4, Sum(Lane.Top, [Jayce], [Renekton], 5), 9);
        Assert.Equal(0.4, Sum(Lane.Mid, [Zed], [Orianna], 5), 9);
    }

    [Fact]
    public void Tabloda_olmayan_ikili_ve_baska_koridor_notr()
    {
        Assert.Empty(LaneRules.Effects(Lane.Top, [Renekton], [Melee0], 5, Table));
        // Zed > Orianna mid'de yazılı; top'ta değil.
        Assert.Empty(LaneRules.Effects(Lane.Top, [Zed], [Orianna], 5, Table));
        // Eşleşmesiz motor: hiç etki yok.
        Assert.Empty(LaneRules.Effects(Lane.Top, [Jayce], [Melee0], 5, Matchups.None));
    }

    [Fact]
    public void Botta_adc_ve_destek_ayri_sayilir()
    {
        var blue = TestTeams.EarlyBlue();
        var red = TestTeams.ScaleRed();

        // Mavi adc counter (+0,4), Kırmızı destek sert counter (−0,8) → net −0,4; iki ayrı etki.
        var effects = LaneRules.Effects(Lane.Bot, [blue.Bot, blue.Support], [red.Bot, red.Support], 5, Table);
        Assert.Equal(2, effects.Count);
        Assert.Equal(-0.4, effects.Sum(e => e.Signed), 9);
    }

    [Fact]
    public void Etki_counteri_atani_tasir()
    {
        var effect = Assert.Single(LaneRules.Effects(Lane.Top, [Melee0], [Jayce], 5, Table));
        Assert.Equal(("K1", TeamSide.Red, Jayce), (effect.Rule, effect.Side, effect.Source));
        Assert.Equal("Sert counter: jayce > melee", effect.Text);
    }

    [Fact]
    public void Tablo_iki_yonlu_ve_tekrari_reddeder()
    {
        Assert.Equal(2, Table.Tier(ChampionRole.Top, "jayce", "melee"));
        Assert.Equal(-2, Table.Tier(ChampionRole.Top, "melee", "jayce"));
        Assert.Equal(0, Table.Tier(ChampionRole.Mid, "jayce", "melee"));
        Assert.Throws<ArgumentException>(() => new Matchups([
            new Matchup(ChampionRole.Top, "a", "b", 1), new Matchup(ChampionRole.Top, "b", "a", 2)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Matchups([new Matchup(ChampionRole.Top, "a", "b", 3)]));
    }

    // K2
    [Fact]
    public void Tank_koridoru_lane_fazinda_yumusatir()
    {
        Assert.Equal(0.7, LaneRules.Damping(Lane.Top, [TankTop], [Jayce], 5).Factor, 9);
        Assert.Equal(0.7, LaneRules.Damping(Lane.Top, [Jayce], [TankTop], 5).Factor, 9);
        Assert.Equal(0.7, LaneRules.Damping(Lane.Top, [TankTop], [TankTop with { }], 5).Factor, 9);   // bir kez
        Assert.Equal(1.0, LaneRules.Damping(Lane.Top, [TankTop], [Jayce], 14).Factor, 9);
        Assert.Equal(1.0, LaneRules.Damping(Lane.Top, [Renekton], [Jayce], 5).Factor, 9);

        var blue = TestTeams.EarlyBlue();   // bot'ta Leona tank ama tampon değil: K2 sadece üst ve orta
        var red = TestTeams.ScaleRed();
        Assert.Equal(1.0, LaneRules.Damping(Lane.Bot, [blue.Bot, blue.Support], [red.Bot, red.Support], 5).Factor, 9);
    }

    // Motorda: eşit draft'ta Mavi üstün Kırmızı üstü sert counter'laması 14. dk'da CS farkına döner. Karşılaştırma: aynı
    // maçlar eşleşmesiz motorla (üstler aynı profil, tek fark tablo).
    [Fact]
    public void Counter_macta_cs_farkina_doner()
    {
        const int matches = 500;
        var table = new Matchups([new Matchup(ChampionRole.Top, "b0", "r0", 2)]);
        var (withRule, without) = (0.0, 0.0);
        var (counter, plain) = (MatchEngine.CreateSimulator(table), MatchEngine.CreateSimulator());
        for (var seed = 0u; seed < matches; seed++)
        {
            var even = TestTeams.Even(seed);
            var blue = new TeamDraft(Top("b0"), even.Blue.Jungle, even.Blue.Mid, even.Blue.Bot, even.Blue.Support);
            var red = new TeamDraft(Top("r0"), even.Red.Jungle, even.Red.Mid, even.Red.Bot, even.Red.Support);

            withRule += TopCsGap(counter.Simulate(new MatchInput(blue, red, even.Seed)));
            without += TopCsGap(plain.Simulate(new MatchInput(blue, red, even.Seed)));
        }

        // Kuralın etkisi = aynı maçlarda counter'lı ile counter'sız üst farkı (2026-12-12: 0,8/dk).
        Assert.True((withRule - without) / matches > 15, $"Counter'ın kattığı CS farkı {(withRule - without) / matches:F1}");
        // Ayna üstlerde fark küçük ama sıfır değil: Mavi üst ~4 CS önde (konumlu simülasyon §8.72'den beri ~3, farm
        // ayarıyla ×1,36). Taraf farkı DENGE.md'de izleniyor; 5'i geçerse bir şey bozulmuş demektir.
        Assert.True(Math.Abs(without / matches) < 5, $"Ayna üst ortalama CS farkı {without / matches:F1}");

        static ChampionProfile Top(string id) => Champ(id, Melee, Fighter, null, new ChampionTags(frontline: 2), power: 6);
    }

    // K1 orman (§8.80-8.81): ormancı eşleşmesi orman akışına, koridorun 3/4'ü ağırlıkta, aynı lane fazında.
    [Theory]
    [InlineData(2, 5, 0.6, "Sert orman counter'ı: jb > jr")]
    [InlineData(1, 13, 0.3, "Orman counter'ı: jb > jr")]
    [InlineData(2, 14, 0.0, null)]     // lane fazı bitti
    public void Orman_counteri_lane_fazinda_yarim_agirlikta(int tier, int minute, double expected, string? text)
    {
        var table = new Matchups([new Matchup(ChampionRole.Jungle, "jb", "jr", tier)]);
        var (jb, jr) = (Jungler("jb"), Jungler("jr"));

        var effects = LaneRules.JungleEffects(jb, jr, minute, table);
        Assert.Equal(expected, effects.Sum(e => e.Signed), 9);
        Assert.Equal(-expected, LaneRules.JungleEffects(jr, jb, minute, table).Sum(e => e.Signed), 9);
        Assert.Equal(text, effects.SingleOrDefault()?.Text);
        // Orman eşleşmesi koridorda geçmez (top'ta aynı ikili nötr), tablosuz motorda etki yok.
        Assert.Empty(LaneRules.Effects(Lane.Top, [jb], [jr], 5, table));
        Assert.Empty(LaneRules.JungleEffects(jb, jr, 5, Matchups.None));
    }

    // Motorda: Mavi ormancı Kırmızı'yı sert counter'larsa 14. dk orman CS farkı ve karnede orman satırı (K1, 13 dk,
    // farm altını). Karşılaştırma: aynı maçlar eşleşmesiz motorla.
    [Fact]
    public void Orman_counteri_macta_cs_farkina_ve_karneye_doner()
    {
        const int matches = 500;
        var table = new Matchups([new Matchup(ChampionRole.Jungle, "jb", "jr", 2)]);
        var (withRule, without, gold) = (0.0, 0.0, 0.0);
        var (counter, plain) = (MatchEngine.CreateSimulator(table), MatchEngine.CreateSimulator());
        for (var seed = 0u; seed < matches; seed++)
        {
            var even = TestTeams.Even(seed);
            var blue = new TeamDraft(even.Blue.Top, Jungler("jb"), even.Blue.Mid, even.Blue.Bot, even.Blue.Support);
            var red = new TeamDraft(even.Red.Top, Jungler("jr"), even.Red.Mid, even.Red.Bot, even.Red.Support);

            var result = counter.Simulate(new MatchInput(blue, red, even.Seed));
            withRule += JungleCsGap(result);
            without += JungleCsGap(plain.Simulate(new MatchInput(blue, red, even.Seed)));
            var rule = Assert.Single(result.Report.Rules, r => r.Rule == "K1");
            Assert.Equal((TeamSide.Blue, RuleContext.Jungle, 13, "Sert orman counter'ı: jb > jr"), (rule.Side, rule.Context, rule.Count, rule.Text));
            gold += rule.Impact;
        }

        // Sert orman counter'ı +0,4/dk: ölçülen ~16 CS (kartopu dahil) ve karnede ~330 altın (doğrudan farm etkisi).
        Assert.InRange((withRule - without) / matches, 8, 25);
        Assert.InRange(gold / matches, 200, 500);
    }

    private static double JungleCsGap(MatchResult result)
    {
        var frame = result.GoldFrames.First(f => f.Minute == 14);
        return frame.Champions[1].Cs - frame.Champions[6].Cs;
    }

    private static ChampionProfile Jungler(string id) =>
        Champ(id, Melee, Fighter, null, new ChampionTags(frontline: 1, mobility: 2), power: 6);

    private static double TopCsGap(MatchResult result)
    {
        var frame = result.GoldFrames.First(f => f.Minute == 14);
        return frame.Champions[0].Cs - frame.Champions[5].Cs;
    }

    private static double Sum(Lane lane, ChampionProfile[] blue, ChampionProfile[] red, int minute) =>
        LaneRules.Effects(lane, blue, red, minute, Table).Sum(e => e.Signed);

    private static ChampionProfile Champ(
        string id, AttackRange range, ChampionClass primary, ChampionClass? secondary, ChampionTags tags, int power = 5) =>
        new(id, id, range, primary, secondary, power, power, power, economy: 2, apShare: 0, tags);
}
