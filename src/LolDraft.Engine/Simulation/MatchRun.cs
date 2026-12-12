using LolDraft.Engine.Events;
using LolDraft.Engine.Randomness;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Tek bir maçın durumu ve dakika döngüsü (DESIGN.md §4.5). Kurallar ayrı dosyalarda (partial):
/// <c>MatchRun.Lanes.cs</c> koridor akışı, sürpriz ve anlatıcı; <c>MatchRun.Jungle.cs</c> orman ve gank;
/// <c>MatchRun.Skirmish.cs</c> nehir çatışması; <c>MatchRun.Objectives.cs</c> objektifler ve son savaş;
/// <c>MatchRun.Siege.cs</c> kuşatma ve throw; <c>MatchRun.Baron.cs</c> Baron'un zamanı; <c>MatchRun.Gold.cs</c> altın kaynakları ve dakika kareleri;
/// <c>MatchRun.Farm.cs</c> CS ve farm altını; <c>MatchRun.Power.cs</c> altından gerçek güç; <c>MatchRun.Pick.cs</c> yakalanma.
/// </summary>
internal sealed partial class MatchRun
{
    // Savaş kill'leri arası süre (sn).
    private const double KillInterval = 1.5;

    private readonly TeamDraft _blue;
    private readonly TeamDraft _red;
    private readonly RandomStreams _random;
    private readonly ScoreSheet _scores = new();
    private readonly List<MatchEvent> _events = [];
    private readonly DeathTracker _deaths = new();

    // Zaman çizelgesi: dakikanın işleri saniye sırasıyla çözülür. Eşit saniyede kayıt sırası (Seq) belirler,
    // böylece sıra her çalıştırmada aynıdır (deterministik).
    private readonly PriorityQueue<Action, (double T, long Seq)> _timeline = new();
    private long _nextSeq;
    private MatchEnd? _end;

    // Koridor eşleşmeleri (counter, K1; LaneRules): bütün maçlarda ortak, salt okunur.
    private readonly Matchups _matchups;

    // Takımların oyun planı (DESIGN.md §4.10, Tactics.cs): [taraf].
    private readonly TeamTactics[] _tactics;

    /// <param name="interactive">
    /// true: ilk cevapsız karar anında durur (<see cref="IMatchSimulator.Play"/>); false: cevapsız karar planın varsayılanı.
    /// </param>
    /// <param name="matchups">Koridor eşleşmeleri (K1); verilmezse yok.</param>
    public MatchRun(MatchInput input, bool interactive, Matchups? matchups = null)
    {
        _matchups = matchups ?? Matchups.None;
        _blue = input.Blue;
        _red = input.Red;
        _random = new RandomStreams(input.Seed);
        _tactics = [new TeamTactics(input.BluePlan, _blue), new TeamTactics(input.RedPlan, _red)];
        _answers = input.Decisions;
        _interactive = interactive;
        AssignRoles();
        CreateWorld();
    }

    private TeamTactics Tactics(TeamSide side) => _tactics[(int)side];

    // Alt sistemlerin zar akışları (DESIGN.md §4.1): her dosya kendi akışını kullanır, biri diğerini kaydırmaz.
    private IRandomSource LaneRng => _random[RandomStream.Lanes];
    private IRandomSource JungleRng => _random[RandomStream.Jungle];
    private IRandomSource InvadeRng => _random[RandomStream.Invade];
    private IRandomSource SkirmishRng => _random[RandomStream.Skirmish];
    private IRandomSource ObjectiveRng => _random[RandomStream.Objective];
    private IRandomSource SplitRng => _random[RandomStream.Split];
    private IRandomSource SiegeRng => _random[RandomStream.Siege];
    private IRandomSource CatchRng => _random[RandomStream.Catch];
    private IRandomSource TowerRng => _random[RandomStream.Towers];
    private IRandomSource BaronRng => _random[RandomStream.Baron];

    public MatchProgress Play()
    {
        // Döküm için draft'ın tek sayısı: son savaştaki takım kuralları farkı (potansiyel güçle). Hiçbir karara girmez;
        // kurallar her savaşta kendi türüne göre ayrıca hesaplanır (DESIGN.md §16.8), etkileri karnede (§16.11).
        // ScoreBreakdown'ın tamamı gibi sadece çıktıda duruyor; kaldırılması ayrı temizlik (§16.11).
        // Ölçeksiz (scale 1): eksen draft'ın kendisi, takım savaşı kurallarının ağırlığından bağımsız (§8.78).
        var draftRules = TeamRules.Effects(FightKind.Final, _blue.Champions, _red.Champions, FinalMinute, c => c.PowerAt(FinalMinute),
            scale: 1);
        _scores.Add(ScoreCategory.Synergy, draftRules.Sum(e => e.Signed));
        RecordGoldFrame(0, 0);

        for (var minute = 1; _end is null && _pending is null; minute++)
        {
            // 1) Kayıt: sabit akışlar (koridor, orman) dakika başında puana yazılır; olaylar saniyesine kaydolur.
            _loopMinute = minute;
            RestoreCarried();
            ScheduleLayout(minute);
            ScheduleBaron(minute);
            ScheduleLanes(minute);
            ScheduleJungle(minute);
            ScheduleSkirmish(minute);
            ScheduleObjective(minute);
            ScheduleCalls(minute);
            ScheduleDecision(minute);
            ScheduleSiege(minute);
            ScheduleCatch(minute);
            ScheduleFarm(minute);

            // 2) Çözüm: saniye sırasıyla. Her iş, kendi saniyesindeki duruma (kim yaşıyor, toplam puan) bakar.
            // Nexus düşerse ya da bir karar cevap bekliyorsa kalan işler iptal edilir.
            while (_end is null && _pending is null && _timeline.TryDequeue(out var job, out _))
                job();
            _timeline.Clear();

            // Dakika bittiyse karesi (bir sonraki dakikanın başı); maç bu dakika bittiyse son kare aşağıda.
            if (_end is null && _pending is null)
                RecordGoldFrame(minute, minute * 60);
        }

        // Karar cevap bekliyor (DESIGN.md §4.10 ②): karar anından önceki olaylar ve o ana kadarki kareler. Cevap ne olursa
        // olsun bunlar aynı: karar kendi saniyesinden önce hiçbir zarı ve durumu etkilemez (DecisionTests).
        if (_pending is { } pending)
        {
            var before = _events.Where(e => e.T < pending.T).OrderBy(e => e.T).ToList();
            return new MatchProgress(null, pending, before, [.. _goldFrames]) { Tracks = _world.Finish(pending.T) };
        }

        // Döngü ancak maç bitince ya da karar beklerken çıkar; ikincisi yukarıda döndü.
        var end = _end ?? throw new InvalidOperationException("Maç bitmeden döngü çıktı.");

        // Olaylar çözüm sırasıyla, yani zaman sırasıyla eklenir; OrderBy (kararlı) güvence için.
        var ordered = _events.OrderBy(e => e.T).ToList();
        var nexusT = ordered.OfType<NexusEvent>().First().T;
        RecordGoldFrame(end.Minute, nexusT);
        var events = ordered.Where(e => e.T <= nexusT).ToArray();
        var tracks = _world.Finish(nexusT);
        var result = new MatchResult(events, _scores.ToBreakdown(), end, _goldFrames, BuildReport(end.Minute, nexusT)) { Tracks = tracks };
        return new MatchProgress(result, null, events, _goldFrames) { Tracks = tracks };
    }

    /// <summary>İşi zaman çizelgesine yazar; dakika içinde saniyesi gelince çözülür.</summary>
    private void At(double t, Action job) => _timeline.Enqueue(job, (t, _nextSeq++));

    private void EndMatch(MatchEnd end) => _end = end;

    /// <summary>
    /// Bir savaşın kill'lerini kendi saniyelerine kaydeder: firstT, firstT + 1.5, ...
    /// Her kill kendi anında yaşayan kurban ve katil arasından seçilir; aradaki olaylarda kurbanlar öldüyse kill düşer.
    /// Zar sırası (her kill için): önce kurban, sonra katil; zarlar savaşın sahibi olan alt sistemin akışından (rng).
    /// </summary>
    private void ScheduleKills(IRandomSource rng, TeamSide winner, IReadOnlyList<ChampionProfile> winners, IReadOnlyList<ChampionProfile> losers,
        int count, double firstT, Func<ChampionProfile, ChampionProfile, string> text)
    {
        var remaining = losers.ToList();

        for (var i = 0; i < count; i++)
        {
            var t = firstT + i * KillInterval;
            At(t, () =>
            {
                var victims = remaining.Where(c => _deaths.IsAlive(c, t)).ToList();
                var killers = winners.Where(c => _deaths.IsAlive(c, t)).ToList();
                if (victims.Count == 0 || killers.Count == 0)
                    return;

                var victim = victims[rng.NextIndex(victims.Count)];
                remaining.Remove(victim);
                var killer = killers[rng.NextIndex(killers.Count)];
                Kill(winner, killer, victim, t, text(killer, victim), assists: killers.Where(c => c != killer).ToList());
            });
        }
    }

    // assists: kill'e katkı veren yaşayan takım arkadaşları (savaş, çatışma, gank); solo kill'de boş.
    private void Kill(TeamSide side, ChampionProfile killer, ChampionProfile victim, double t, string text, Lane? lane = null,
        IReadOnlyCollection<ChampionProfile>? assists = null)
    {
        // Ödül, kurbanın ölmeden önceki altınıyla hesaplanır.
        var bounty = KillBounty(victim, t);
        var until = _deaths.Kill(victim, t);
        _world.Die(victim.Id, t, until);
        _gold.Died(victim, t, until);
        GiveKillGold(killer, assists ?? [], bounty);
        // Maçın ilk kill'i "İlk kan!" ön ekiyle yazılır (DESIGN.md §4.7). Kill'ler zaman sırasıyla çözüldüğü için
        // işlenen ilk kill zaman çizelgesinde de ilktir. Büyük ödül "Shutdown!" olarak anlatılır.
        var prefix = (_deaths.Kills == 1 ? "İlk kan! " : "") + (bounty >= ShutdownToNarrate ? "Shutdown! " : "");
        var suffix = bounty >= ShutdownToNarrate ? $" (+{bounty} ödül altını)" : "";
        _events.Add(new KillEvent(t, prefix + text + suffix, side, killer.Id, victim.Id, until, lane, bounty));
    }

    // Sıra takım sırasıdır (top, jungle, mid, bot, support); zarla seçilen indeksler bu sıraya göre.
    private List<ChampionProfile> AliveAt(TeamSide side, double t) =>
        Team(side).Champions.Where(c => _deaths.IsAlive(c, t)).ToList();

    private TeamDraft Team(TeamSide side) => side == TeamSide.Blue ? _blue : _red;
}
