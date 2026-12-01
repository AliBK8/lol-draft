using LolDraft.Engine.Events;

namespace LolDraft.Engine.Tests;

/// <summary>Savaş sonrası ve ace kararları (DESIGN.md §4.10 ②, §8.64): tek taraflı, kazanan seçer.</summary>
public sealed class FollowUpTests
{
    private const int MatchCount = 300;

    private readonly IMatchSimulator _simulator = MatchEngine.CreateSimulator();

    // Seçen, kararın saniyesinden 12 sn önceki objektif savaşını kazanan; diğerinin cevabına motor bakmaz.
    [Fact]
    public void Secen_savasi_kazanan_ve_digerinin_cevabi_onemsiz()
    {
        var count = 0;
        foreach (var (input, answers, pending, events) in FollowUps())
        {
            var fight = events.OfType<ObjectiveEvent>().Last(o => o.T + 12 == pending.T);
            Assert.Equal(fight.Side, pending.Decider);

            var options = Decisions.Options(pending.Kind);
            foreach (var mine in options)
            {
                MatchResult Run(DecisionOption theirs)
                {
                    var answer = pending.Decider == TeamSide.Blue ? new DecisionAnswer(mine, theirs) : new DecisionAnswer(theirs, mine);
                    return Finish(input, [.. answers, answer]);
                }

                var a = Run(options[0]);
                var b = Run(options[1]);
                Assert.Equal(a.End, b.End);
                Assert.Equal(a.Events.Where(e => e is not DecisionEvent), b.Events.Where(e => e is not DecisionEvent));
            }

            count++;
        }

        Assert.True(count > 20, $"{count} savaş sonrası kararı");
    }

    // Kuleye dön (varsayılan): karar anında kule (eski savaş sonrası itiş). Kovala: o an kule yok; kill'ler kovalamanın
    // saniyesinden (karar + 6 sn) itibaren, kovalama ya da ters dönme metniyle.
    [Fact]
    public void Kovala_kule_yerine_kacanlari_yakalar()
    {
        var (chases, kills) = (0, 0);
        foreach (var (input, answers, pending, events) in FollowUps().Where(f => f.Pending.Kind == DecisionKind.Chase))
        {
            var objective = events.OfType<ObjectiveEvent>().Last(o => o.T + 12 == pending.T).Objective;
            var side = pending.Decider!.Value;
            DecisionAnswer Answer(DecisionOption o) => side == TeamSide.Blue ? new(o, DecisionOption.Push) : new(DecisionOption.Push, o);

            var push = Finish(input, [.. answers, Answer(DecisionOption.Push)]);
            var chase = Finish(input, [.. answers, Answer(DecisionOption.Chase)]);
            Assert.DoesNotContain(chase.Events.OfType<TowerEvent>(), e => e.T == pending.T && e.Side == side);
            var chaseKills = chase.Events.OfType<KillEvent>()
                .Where(k => k.T >= pending.FightT && k.T < pending.FightT + 10
                            && (k.Text.Contains("ormanda yakalandı") || k.Text.Contains("ters döndü")))
                .ToList();
            Assert.All(chaseKills, k => Assert.Equal(k.Text.Contains("ters döndü") ? side.Opponent() : side, k.Side));
            // Kuleye dönen kuleyi o saniyede alır; itişin koridorunda (ejder/Elder bot, Herald mid, Baron hepsi) kule kaldıysa.
            Lane[] lanes = objective switch
            {
                Objective.Dragon or Objective.Elder => [Lane.Bot],
                Objective.Herald => [Lane.Mid],
                _ => [Lane.Top, Lane.Mid, Lane.Bot],
            };
            var left = lanes.Any(l => events.OfType<TowerEvent>().Count(e => e.Side == side && e.Lane == l && e.T < pending.T) < 3);
            // Kule yürüyerek (§17.12): kazananlar karar anında kuleye yürür, kule varınca düşer (yolda bir çağrı gelmezse);
            // o koridorda kule kalmadıysa yürüyüş yok.
            if (!left)
                Assert.DoesNotContain(push.Events.OfType<TowerEvent>(), e => e.T >= pending.T && e.T <= pending.T + 40 && e.Side == side
                                                                                && e.Text.Contains("savaşın ardından") && lanes.Contains(e.Lane));
            chases++;
            kills += chaseKills.Count;
        }

        Assert.True(chases > 10 && kills > 0, $"kovalama {chases}, kill {kills}");
    }

    // Ace (rakibin en fazla 1'i ayakta, kapıya dayanmış): Bitir 28 sn sonra (üsse yürüyüş) şartsız kuşatma (kapı ya da
    // bitirme).
    [Fact]
    public void Ace_bitir_yuruyusten_sonra_kusatma()
    {
        var aces = 0;
        // Konumlu simülasyonda ace seyrek (savaşa yetişemeyen ölmez, kaybeden takımın ayakta kalanı artar): kovalamalar
        // varsayılanla geçilip maçtaki ilk ace aranır.
        foreach (var (input, answers, pending, events) in FollowUps(skipChases: true).Where(f => f.Pending.Kind == DecisionKind.Ace))
        {
            var side = pending.Decider!.Value;
            var dead = events.OfType<KillEvent>().Count(k => k.Side == side && k.T < pending.T && k.Until > pending.T);
            Assert.True(dead >= 4, $"ace kararında {dead} ölü rakip");
            var finish = Finish(input, [.. answers, side == TeamSide.Blue
                ? new DecisionAnswer(DecisionOption.Finish, DecisionOption.Reset)
                : new DecisionAnswer(DecisionOption.Reset, DecisionOption.Finish)]);
            Assert.Contains(finish.Events.OfType<SiegeEvent>(), s => s.T == pending.FightT && s.Side == side);
            aces++;
        }

        Assert.True(aces > 0, "ace kararı yok");
    }

    // Kararlar cevapsızken varsayılanla oynayarak ilk savaş sonrası ya da ace kararına kadar gider.
    private IEnumerable<(MatchInput Input, List<DecisionAnswer> Answers, DecisionPoint Pending, IReadOnlyList<MatchEvent> Events)> FollowUps(
        bool skipChases = false)
    {
        for (uint seed = 0; seed < (skipChases ? 3 * MatchCount : MatchCount); seed++)
        {
            var input = seed % 2 == 0 ? TestTeams.Match(seed) : TestTeams.Even(seed);
            var answers = new List<DecisionAnswer>();
            var progress = _simulator.Play(input);
            while (progress.Pending is { } pending)
            {
                if (Decisions.IsOneSided(pending.Kind) && !(skipChases && pending.Kind == DecisionKind.Chase))
                {
                    yield return (input, answers, pending, progress.Events);
                    break;
                }

                answers.Add(new DecisionAnswer(pending.BlueDefault, pending.RedDefault));
                progress = _simulator.Play(With(input, answers));
            }
        }
    }

    // Verilen cevaplardan sonra kalan kararlar varsayılanla (etkileşimsiz Simulate).
    private MatchResult Finish(MatchInput input, IReadOnlyList<DecisionAnswer> answers) => _simulator.Simulate(With(input, answers));

    private static MatchInput With(MatchInput input, IReadOnlyList<DecisionAnswer> answers) =>
        new(input.Blue, input.Red, input.Seed, input.BluePlan, input.RedPlan, [.. answers]);
}
