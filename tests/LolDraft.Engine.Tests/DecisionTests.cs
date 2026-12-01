using LolDraft.Engine.Events;
using LolDraft.Engine.Simulation;

namespace LolDraft.Engine.Tests;

/// <summary>Maç içi karar anları (DESIGN.md §4.10 ②, F2): ejder kararı ve parça parça simülasyon.</summary>
public sealed class DecisionTests
{
    private const int MatchCount = 150;

    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();

    // Asıl sözleşme: karar anından önceki olaylar cevaptan bağımsız; aynı girdi aynı maç.
    [Fact]
    public void Karardan_onceki_olaylar_her_cevapta_birebir_ayni()
    {
        var stops = 0;
        foreach (var input in Inputs())
        {
            var first = _simulator.Play(input);
            if (first.Pending is not { } pending)
                continue;

            stops++;
            Assert.All(first.Events, e => Assert.True(e.T < pending.T));
            Assert.Equal(0, pending.Index);
            var lead = pending.Kind switch
            {
                DecisionKind.LateGame => 0,
                DecisionKind.Chase => 6,
                DecisionKind.Ace => 28,
                _ => 60,
            };
            Assert.Equal(pending.T + lead, pending.FightT);
            foreach (var answer in AnswersFor(pending.Kind))
            {
                var next = _simulator.Play(With(input, answer));
                Assert.Equal(first.Events, next.Events.Where(e => e.T < pending.T));
                // Sonraki karar (varsa) daha sonra ve sırası 1.
                if (next.Pending is { } later)
                {
                    Assert.True(later.T > pending.T);
                    Assert.Equal(1, later.Index);
                }
            }
        }

        Assert.True(stops > MatchCount / 2, $"karar anı {stops}");
    }

    // Bütün kararlar cevaplıysa Play ile Simulate aynı maçı oynar; cevapsız Simulate planın varsayılanını oynar.
    [Fact]
    public void Cevaplanan_mac_Simulate_ile_ayni_varsayilan_plandan()
    {
        foreach (var input in Inputs())
        {
            var answers = new List<DecisionAnswer>();
            var progress = _simulator.Play(input);
            while (progress.Pending is { } pending)
            {
                answers.Add(new DecisionAnswer(pending.BlueDefault, pending.RedDefault));
                progress = _simulator.Play(With(input, [.. answers]));
            }

            var withDefaults = _simulator.Simulate(input);
            Assert.Equal(withDefaults.Events, progress.Result!.Events);
            Assert.Equal(withDefaults.End, progress.Result.End);
            Assert.Equal(answers.Count, withDefaults.Events.OfType<DecisionEvent>().Count());
        }
    }

    [Fact]
    public void Kararlar_ejder_Elder_ve_gec_oyunda()
    {
        var decisions = 0;
        var kinds = new HashSet<DecisionKind>();
        foreach (var input in Inputs())
        {
            var events = _simulator.Simulate(input).Events;
            var list = events.OfType<DecisionEvent>().ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var d = list[i];
                Assert.Equal(i, d.Index);
                switch (d.Kind)
                {
                    case DecisionKind.Dragon:
                        Assert.True(d.Objective is Objective.Dragon or Objective.Elder);
                        Assert.True(d.T + 60 >= 14 * 60 + 30, $"karar {d.T}");
                        break;
                    case DecisionKind.Chase or DecisionKind.Ace:
                        // Savaş sonrası ve ace (§8.64): 20. dakikadan sonraki objektif savaşından 12 sn sonra.
                        Assert.Null(d.Objective);
                        Assert.True(d.T >= 19 * 60 + 30 + 12, $"karar {d.T}");
                        Assert.Contains(events.OfType<ObjectiveEvent>(), o => o.T + 12 == d.T);
                        break;
                    default:
                        // Geç oyun: 24:30'da bir kez, objektifsiz.
                        Assert.Null(d.Objective);
                        Assert.Equal(24 * 60 + 30, d.T);
                        break;
                }

                Assert.True(Decisions.IsValid(d.Kind, d.Blue) && Decisions.IsValid(d.Kind, d.Red));
                Assert.NotEqual("", d.Text);
                kinds.Add(d.Kind);
                decisions++;
            }
        }

        Assert.True(decisions > 0);
        // Ace konumlu simülasyonda seyrek (savaşa yetişemeyen ölmez, §17.12; ~%1 maç): varlığı FollowUpTests'te geniş
        // örneklemle aranır. Diğer türlerin hepsi görülür.
        Assert.Equal(Enum.GetValues<DecisionKind>().Where(k => k != DecisionKind.Ace).Order(), kinds.Where(k => k != DecisionKind.Ace).Order());
    }

    // Savaş × takas: savaşan ejderi rakipsiz alır (kill yok), takas eden karar anında kule koridorunda toplanır ve
    // (kule kaldıysa, yaşayan varsa) objektif saniyesinde kule alır.
    [Fact]
    public void Savas_takas_rakipsiz_objektif_ve_takas_kulesi()
    {
        var (uncontested, towers, split) = (0, 0, 0);
        foreach (var input in Inputs())
        {
            var first = _simulator.Play(input);
            if (first.Pending is not { Kind: DecisionKind.Dragon } pending)
                continue;

            var result = _simulator.Simulate(With(input, new DecisionAnswer(DecisionOption.Fight, DecisionOption.Trade)));
            var events = result.Events;
            if (result.End.Minute * 60 < pending.FightT)
                continue;

            // Takas eden ya tek grup (tek koridorda kule kaldıysa) ya da bölünmüş: 4-1 / 3-2 (§8.59), midci ortada.
            var layout = events.OfType<LayoutEvent>().Single(l => l.T == pending.T && l.Side == TeamSide.Red);
            Assert.Contains(layout.Layout, (MapLayout[])[MapLayout.Group, MapLayout.OneFour]);
            if (layout.Layout == MapLayout.OneFour)
            {
                Assert.Equal(Lane.Mid, layout.Posts[2]);
                Assert.Contains(layout.Posts.Count(p => p == Lane.Mid), (int[])[1, 2]);
                split++;
            }
            var objective = events.OfType<ObjectiveEvent>().SingleOrDefault(o => o.T == pending.FightT);
            if (objective is not null)
            {
                Assert.Equal(TeamSide.Blue, objective.Side);
                Assert.False(objective.Contested);
                uncontested++;
            }

            Assert.DoesNotContain(events.OfType<KillEvent>(), k => k.T > pending.FightT && k.T <= pending.FightT + 8 && k.Text.Contains("Takım savaşında"));
            // Bölünmüş takasta iki grup ayrı kule dener: en fazla iki kule, her biri bir grubun koridorunda. Kule yürüyerek
            // (§17.12): grup o saniyede kuleye yürür, varınca düşer.
            var traded = events.OfType<TowerEvent>().Where(w => w.T >= pending.FightT && w.T <= pending.FightT + 30
                                                                 && w.Side == TeamSide.Red && w.Text.Contains("takasta")).ToList();
            Assert.True(traded.Count <= layout.Posts.Distinct().Count());
            foreach (var tower in traded)
            {
                Assert.Contains((Lane?)tower.Lane, layout.Posts);
                Assert.Contains("takasta", tower.Text);
                towers++;
            }
        }

        Assert.True(uncontested > 0 && towers > 0 && split > 0, $"rakipsiz {uncontested}, takas kulesi {towers}, bölünmüş {split}");
    }

    // Takas × takas: o saniyede objektif yok; objektif bir dakika (ya da ilk boş dakika) sonra kararsız savaşla açılır.
    [Fact]
    public void Iki_taraf_da_birakirsa_objektif_sonra_kararsiz_savasla()
    {
        var reopened = 0;
        foreach (var input in Inputs())
        {
            var first = _simulator.Play(input);
            if (first.Pending is not { Kind: DecisionKind.Dragon } pending)
                continue;

            var both = new DecisionAnswer(DecisionOption.Trade, DecisionOption.Trade);
            var result = _simulator.Simulate(With(input, both));
            var events = result.Events;
            Assert.DoesNotContain(events.OfType<ObjectiveEvent>(), o => o.T == pending.FightT);
            var later = events.OfType<ObjectiveEvent>().FirstOrDefault(o => o.T > pending.FightT);
            if (later is null || later.Objective != pending.Objective)
                continue;

            Assert.True(later.Contested);
            Assert.DoesNotContain(events.OfType<DecisionEvent>(), d => Math.Abs(d.T + 60 - later.T) < 1e-9);
            reopened++;
        }

        Assert.True(reopened > 0);
    }

    // Seçmeyen planını oynar: Split ejderi bırakır, diğerleri savaşır.
    [Fact]
    public void Varsayilan_cevap_plandan()
    {
        var pendings = Enumerable.Range(0, 50)
            .Select(seed => new MatchInput(TestTeams.EarlyBlue(), TestTeams.ScaleRed(), new Seed((uint)seed), GamePlan.Split,
                GamePlan.DragonLate))
            .Select(input => _simulator.Play(input).Pending)
            .OfType<DecisionPoint>()
            .ToList();

        Assert.NotEmpty(pendings);
        Assert.All(pendings, p => Assert.Equal((DecisionOption.Trade, DecisionOption.Fight), (p.BlueDefault, p.RedDefault)));
    }

    // Geç oyun (F3): Split 1-4'e, Grupla Grup'a geçer; düzen seçici 3 dakika (25-27. dk) o takıma dokunmaz.
    [Fact]
    public void Gec_oyun_karari_duzeni_uc_dakika_tutar()
    {
        var checkedCount = 0;
        foreach (var input in Inputs())
        {
            var (answers, pending) = PlayUntil(input, DecisionKind.LateGame);
            if (pending is null)
                continue;

            answers.Add(new DecisionAnswer(DecisionOption.Split, DecisionOption.Group));
            var result = _simulator.Simulate(With(input, [.. answers]));
            var events = result.Events;
            var blue = events.OfType<LayoutEvent>().LastOrDefault(l => l.Side == TeamSide.Blue && l.T <= pending.T);
            var red = events.OfType<LayoutEvent>().LastOrDefault(l => l.Side == TeamSide.Red && l.T <= pending.T);
            Assert.Equal(MapLayout.OneFour, blue?.Layout);
            Assert.Equal(MapLayout.Group, red?.Layout);
            // Bekleme: 27. dakikanın sonuna kadar düzen değişikliği sadece karar anlarından (takas) gelir.
            var decided = events.OfType<DecisionEvent>().Select(d => d.T).ToHashSet();
            Assert.DoesNotContain(events.OfType<LayoutEvent>(), l => l.T > pending.T && l.T < 27 * 60 && !decided.Contains(l.T));
            checkedCount++;
        }

        Assert.True(checkedCount > 0);
    }

    // İstenen türdeki ilk karara kadar öncekileri varsayılanla cevaplar; o karar yoksa null.
    private (List<DecisionAnswer> Answers, DecisionPoint? Pending) PlayUntil(MatchInput input, DecisionKind kind)
    {
        var answers = new List<DecisionAnswer>();
        var progress = _simulator.Play(input);
        while (progress.Pending is { } pending)
        {
            if (pending.Kind == kind)
                return (answers, pending);
            answers.Add(new DecisionAnswer(pending.BlueDefault, pending.RedDefault));
            progress = _simulator.Play(With(input, [.. answers]));
        }

        return (answers, null);
    }

    // Türün dört cevap çifti (iki seçenek × iki seçenek).
    private static IEnumerable<DecisionAnswer> AnswersFor(DecisionKind kind)
    {
        var options = Decisions.Options(kind);
        return options.SelectMany(b => options.Select(r => new DecisionAnswer(b, r)));
    }

    // Takas kulesi gerçek bir kule altını (§8.59): kuleyi yıkan grup kaç kişi olursa olsun takıma toplam 450 (herkese 50,
    // yıkanlara kalan 200); bot'taki objektif sonrası itiş eski kuralla 400. Defter olaylarla tutarlı kalır.
    [Fact]
    public void Takas_kulesi_bir_kule_altini_getirir()
    {
        var traded = 0;
        foreach (var input in Inputs())
        {
            var first = _simulator.Play(input);
            if (first.Pending is not { Kind: DecisionKind.Dragon })
                continue;

            var run = new MatchRun(With(input, new DecisionAnswer(DecisionOption.Fight, DecisionOption.Trade)), interactive: false);
            var events = run.Play().Result!.Events;
            traded += events.OfType<TowerEvent>().Count(e => e.Side == TeamSide.Red && e.Text.Contains("takasta"));
            var towerGold = events.OfType<TowerEvent>().Where(e => e.Side == TeamSide.Red).Sum(e => e.Lane == Lane.Bot ? 400.0 : 450.0);
            Assert.Equal(towerGold, input.Red.Champions.Sum(c => run.Gold.Earned(c, GoldSource.Tower)), 6);
        }

        Assert.True(traded > 0);
    }

    private static MatchInput With(MatchInput input, params DecisionAnswer[] answers) =>
        new(input.Blue, input.Red, input.Seed, input.BluePlan, input.RedPlan, answers);

    private static IEnumerable<MatchInput> Inputs()
    {
        for (uint seed = 0; seed < MatchCount; seed++)
            yield return seed % 2 == 0 ? TestTeams.Match(seed) : TestTeams.Even(seed);
    }
}
