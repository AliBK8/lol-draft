// Denge aracı (DESIGN.md §9): motoru rastgele draft'larla çalıştırıp hedeflerle karşılaştırır.
// Her draft ayna oynanır (A Mavi/B Kırmızı, sonra yer değiştirip aynı seed): draft etkisi iki tarafa eşit dağılır,
// Mavi'nin %50'den sapması saf taraf etkisidir.
using System.Text;
using LolDraft.Balance;
using LolDraft.Engine;
using LolDraft.Infrastructure.Champions;

// Çıktı dosyaya/boruya yönlendirilince de Türkçe karakterler bozulmasın.
Console.OutputEncoding = Encoding.UTF8;

var options = BalanceOptions.Parse(args);
var pool = ChampionPool.Load(options.ChampionsPath);
if (options.Check)
{
    PoolCheck.Print(pool, Console.Out);
    return;
}

var drafter = new RandomDrafter(pool, options.Seed, options.OffRoleRate);
// Koridor eşleşmeleri (K1): oyunla aynı dosya ve okuyucu (MatchupFile); --matchups none ile yok.
Matchups? matchups = null;
if (options.MatchupsPath is { } matchupsPath)
{
    using var matchupsFile = File.OpenRead(matchupsPath);
    matchups = MatchupFile.Parse(matchupsFile);
}

var simulator = MatchEngine.CreateSimulator(matchups);
var stats = new BalanceStats(new IdentityClassifier(pool));

if (options.Plans)
{
    // Plan ölçümü: plan zarları draft dizisinden ayrı üreteçte (aynı --seed aynı draft'lar ve aynı planlar).
    var planRandom = new Random(options.Seed + 1);
    var plans = new PlanStats();
    for (var i = 0; i < options.Drafts; i++)
    {
        var (a, b) = drafter.NextPair();
        var seed = drafter.NextSeed();
        var (planA, planB) = (PlanStats.Random(planRandom), PlanStats.Random(planRandom));

        plans.Add(a, b, planA, planB, simulator.Simulate(new MatchInput(a, b, seed, planA, planB)));
        plans.Add(b, a, planB, planA, simulator.Simulate(new MatchInput(b, a, seed, planB, planA)));
    }

    plans.Print(Console.Out);
    return;
}

if (options.Decisions)
{
    // Karar ölçümü: seçim zarları draft dizisinden ayrı üreteçte (aynı --seed aynı draft'lar ve aynı seçimler).
    var choiceRandom = new Random(options.Seed + 2);
    var decisions = new DecisionStats();
    for (var i = 0; i < options.Drafts; i++)
    {
        var (a, b) = drafter.NextPair();
        var seed = drafter.NextSeed();
        decisions.Play(simulator, new MatchInput(a, b, seed), choiceRandom);
        decisions.Play(simulator, new MatchInput(b, a, seed), choiceRandom);
    }

    decisions.Print(Console.Out);
    return;
}

for (var i = 0; i < options.Drafts; i++)
{
    var (a, b) = drafter.NextPair();
    var seed = drafter.NextSeed();

    stats.Add(a, b, simulator.Simulate(new MatchInput(a, b, seed)), options.PowerGapBucket, options.EarlyCompThreshold);
    stats.Add(b, a, simulator.Simulate(new MatchInput(b, a, seed)), options.PowerGapBucket, options.EarlyCompThreshold);
}

BalanceReport.Print(stats, options, Console.Out);
