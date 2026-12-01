using LolDraft.Domain;
using LolDraft.Engine;

namespace LolDraft.Application.Matches;

/// <summary>
/// Oynanmış bir maç: tekrar izlemenin tek kaynağı dondurulmuş belgedir (<see cref="Replay"/>: olaylar, dakika kareleri,
/// karne). Seed ve motor sürümü sadece teşhis için (aynı seed'le yeniden simülasyon denge ayarından sonra başka maç verir).
/// </summary>
/// <param name="BlueTeam">Bu maçta mavi olan takım koltuğu; motorun renkleri koltuğa bununla çevrilir.</param>
/// <param name="EngineVersion">Motor derlemesinin kimliği (kod değişince değişir; deterministik derleme).</param>
public sealed record MatchRecord(
    MatchId Id, LobbyCode Lobby, int GameNumber, TeamSlot BlueTeam, Seed Seed, string EngineVersion, Instant PlayedAt,
    Replay Replay);

/// <summary>
/// Maçın bir adımı: ya bitti (<see cref="Finished"/>, kaydedilir ve yayınlanır: MatchReady) ya da bir karar anına geldi
/// (<see cref="Progress"/>: karar anına kadarki belge, yayınlanır: MatchProgress).
/// </summary>
public sealed record MatchStep(MatchRecord? Finished, LiveReplay? Progress);

/// <summary>
/// Draft'ı biten maçı oynatır (DESIGN.md §8.15, §4.10 ②): draft → motor girdisi → simülasyon. Maç karar anlarıyla parça
/// parça oynanır: sunucu ilk cevapsız karar anına kadar simüle eder, iki takım seçince (ya da süre dolunca) maç baştan,
/// aynı seed ve büyüyen cevap listesiyle yeniden simüle edilir; ara durum saklanmaz (seed + cevaplar yeter).
/// Lobinin kilidi altında çağrılır (hamle ya da saat tikinin içinde): "draft bitti / karar verildi" ile "sonuç yazıldı"
/// arasına başka hamle giremez. Simülasyon ~1 ms, kilidi uzatmaz.
/// </summary>
public sealed class PlayMatch(PlanAdvisor advisor, IMatchSimulator simulator, ISecureRandom random)
{
    /// <summary>İstemcinin oynatma hızı: 1 oyun dakikası 3 sn (web/src/match/timeline.ts GAME_SECONDS_PER_SECOND).</summary>
    public const double GameSecondsPerSecond = 20;

    /// <summary>Karar anında seçim süresi (DESIGN.md §4.10 ②: ~15 sn).</summary>
    public static readonly TimeSpan DecisionWindow = TimeSpan.FromSeconds(15);

    // Ağ ve sayfanın yüklenmesi için pay: oynatma karar anına bundan biraz geç varabilir.
    private static readonly TimeSpan DecisionSlack = TimeSpan.FromSeconds(2);

    private static readonly string EngineVersion =
        typeof(IMatchSimulator).Assembly.ManifestModule.ModuleVersionId.ToString("N");

    /// <summary>
    /// Lobinin maçını bir adım ilerletir: draft yeni bittiyse maçı başlatır, cevabı hazır karar varsa kesinleştirir, sonra
    /// simüle eder. Maç bittiyse sonucu seriye yazar; karar anına geldiyse kararı açar. Yapacak bir şey yoksa (draft
    /// sürüyor ya da karar cevap bekliyor) null. Kayıt kilidin dışında depoya yazılır (depo async).
    /// </summary>
    public MatchStep? Advance(Lobby lobby, Instant now)
    {
        ArgumentNullException.ThrowIfNull(lobby);

        var series = lobby.Series;
        if (series.CurrentDraft?.Outcome is null)
            return null;

        if (series.Live is null)
        {
            // Seed CSPRNG'den: oyuncular tahmin edemez (DESIGN.md §8.6) ve istemciye hiç gönderilmez.
            Ensure(lobby.StartMatch(BitConverter.ToUInt32(random.Bytes(sizeof(uint))), now));
        }

        var live = series.Live!;
        if (live.Pending is { IsComplete: false })
            return null;
        if (live.Pending is { IsComplete: true })
            Ensure(lobby.CommitDecision(now));

        var input = Input(lobby);
        var progress = simulator.Play(input);
        if (progress.Pending is { } pending)
        {
            // Son an: oynatmanın karar anına varacağı tahmini an (son kaldığı yerden 20× hızla) + seçim süresi.
            // Hızlı izleyen (zaman çizelgesinde ileri saran) karar anında yavaşı bekler.
            var travel = TimeSpan.FromSeconds(Math.Max(0, pending.T - live.ResumeGameSecond) / GameSecondsPerSecond);
            var defaults = new MatchDecisionAnswer(
                DecisionNames.FromEngine(pending.BlueDefault), DecisionNames.FromEngine(pending.RedDefault));
            Side? decider = pending.Decider is { } side ? (side == TeamSide.Blue ? Side.Blue : Side.Red) : null;
            Ensure(lobby.AskDecision(new PendingDecision(pending.Index, DecisionNames.FromEngine(pending.Kind), pending.T,
                defaults, now + travel + DecisionWindow + DecisionSlack, decider), now));
            return new MatchStep(null, MatchReplay.CreateLive(series.GameNumber, series.BlueTeam, input, progress, pending));
        }

        return new MatchStep(Finish(lobby, input, progress.Result!, now), null);
    }

    /// <summary>
    /// Oynanan maç bir kararda bekliyorsa karar anına kadarki belge (yeniden bağlanan oyuncu için); yoksa null.
    /// Durumu değiştirmez.
    /// </summary>
    public LiveReplay? Current(Lobby lobby)
    {
        ArgumentNullException.ThrowIfNull(lobby);

        if (lobby.Series.Live?.Pending is null)
            return null;
        var input = Input(lobby);
        var progress = simulator.Play(input);
        return progress.Pending is { } pending
            ? MatchReplay.CreateLive(lobby.Series.GameNumber, lobby.Series.BlueTeam, input, progress, pending)
            : null;
    }

    // Draft + seed + cevaplanmış kararlar → motor girdisi (aynı girdi aynı maç).
    private MatchInput Input(Lobby lobby)
    {
        var draft = lobby.Series.CurrentDraft!.Outcome!;
        var live = lobby.Series.Live!;
        var (blue, red) = (advisor.Team(draft.Blue), advisor.Team(draft.Red));
        return new MatchInput(blue, red, new Seed(live.Seed), PlanAdvisor.ToEngine(draft.BluePlan),
            PlanAdvisor.ToEngine(draft.RedPlan), [.. live.Answers.Select(DecisionNames.ToEngine)]);
    }

    private MatchRecord Finish(Lobby lobby, MatchInput input, MatchResult result, Instant now)
    {
        var series = lobby.Series;
        var draft = series.CurrentDraft!.Outcome!;
        var seed = new Seed(series.Live!.Seed);
        var (blue, red) = (advisor.Team(draft.Blue), advisor.Team(draft.Red));
        // Oyun planları (DESIGN.md §4.10): seçmeyen Dengeli (DraftSession). Uyum replay'e de yazılır (karne).
        var plans = new MatchPlans(draft.BluePlan, MatchEngine.PlanFit(blue, PlanAdvisor.ToEngine(draft.BluePlan)),
            draft.RedPlan, MatchEngine.PlanFit(red, PlanAdvisor.ToEngine(draft.RedPlan)));

        var id = MatchId.FromBytes(random.Bytes(MatchId.ByteLength));
        // Maç numarası ve mavi takım yazmadan önce okunur: RecordGame seriyi bir sonraki maça geçirir.
        // Belge seriye yazmadan önce üretilir: çeviri hata verirse (sözleşmede olmayan olay) skor da yazılmaz.
        var gameNumber = series.GameNumber;
        var blueTeam = series.BlueTeam;
        var replay = MatchReplay.Create(id, gameNumber, blueTeam, input, result, plans);
        var record = new MatchRecord(id, lobby.Code, gameNumber, blueTeam, seed, EngineVersion, now, replay);

        var winner = result.End.Winner == TeamSide.Blue ? Side.Blue : Side.Red;
        Ensure(lobby.RecordGame(winner, id, now));
        return record;
    }

    // Sunucunun kendi adımları kilit altında, sırası belli: başarısızlık bir programlama hatasıdır.
    private static void Ensure(Result result)
    {
        if (result.IsFailure)
            throw new InvalidOperationException($"Maç adımı yazılamadı: {result.Error!.Code}");
    }
}

/// <summary>Maçın planları ve draft'a uyumları (DESIGN.md §4.10): replay'de, rakibin planı maç sonunda görünür.</summary>
public sealed record MatchPlans(MatchPlan Blue, PlanFit BlueFit, MatchPlan Red, PlanFit RedFit);
