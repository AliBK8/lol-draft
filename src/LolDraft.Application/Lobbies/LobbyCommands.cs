using LolDraft.Application.Matches;
using LolDraft.Domain;

namespace LolDraft.Application.Lobbies;

/// <summary>
/// Oyuncunun lobideki hamleleri (hub'dan gelir): hazır, ban, pick, swap, kilitle, plan, karar.
/// Her hamle lobinin kilidi altında koşar ve başarılıysa yeni durumu aynı kilidin altında üretir;
/// böylece yayınlanan görüntü tam olarak bu hamleden sonraki durumdur (araya başka hamle giremez).
/// Hamle draft'ı bitirdiyse (ikinci plan) ya da karar anını kapattıysa (ikinci seçim) maç aynı kilidin altında
/// ilerler (<see cref="PlayMatch"/>).
/// </summary>
public sealed class LobbyCommands(
    ILobbyRepository lobbies, IClock clock, PlayMatch playMatch, IMatchRepository matches, PlanAdvisor plans)
{
    public Task<Result<LobbyUpdate>> Ready(GuestIdentity who, ActionId action, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.Ready(who.Player, action, DraftTimings.Default, now), ct);

    public Task<Result<LobbyUpdate>> Ban(GuestIdentity who, ActionId action, ChampionId champion, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.Ban(who.Player, action, champion, now), ct);

    public Task<Result<LobbyUpdate>> Pick(GuestIdentity who, ActionId action, ChampionId champion, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.Pick(who.Player, action, champion, now), ct);

    public Task<Result<LobbyUpdate>> SkipBan(GuestIdentity who, ActionId action, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.SkipBan(who.Player, action, now), ct);

    public Task<Result<LobbyUpdate>> SwapRoles(GuestIdentity who, ActionId action, Role a, Role b, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.SwapRoles(who.Player, action, a, b, now), ct);

    public Task<Result<LobbyUpdate>> LockLineup(GuestIdentity who, ActionId action, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.LockLineup(who.Player, action, now), ct);

    /// <summary>Oyun planı (DESIGN.md §4.10). İkinci plan draft'ı bitirir: maç aynı kilidin altında oynanır.</summary>
    public Task<Result<LobbyUpdate>> ChoosePlan(GuestIdentity who, ActionId action, MatchPlan plan, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.ChoosePlan(who.Player, action, plan, now), ct);

    /// <summary>Plan kilidini açar (§8.58).</summary>
    public Task<Result<LobbyUpdate>> UnlockPlan(GuestIdentity who, ActionId action, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.UnlockPlan(who.Player, action, now), ct);

    /// <summary>Karar anında seçim (DESIGN.md §4.10 ②). İkinci seçim kararı kapatır: maç aynı kilidin altında sürer.</summary>
    public Task<Result<LobbyUpdate>> Decide(GuestIdentity who, ActionId action, MatchDecisionOption option, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.Decide(who.Player, action, option, now), ct);

    /// <summary>
    /// Oynanan maç kararda bekliyorsa karar anına kadarki belge (yeniden bağlanan oyuncuya; hub gönderir). Durum
    /// değişmez.
    /// </summary>
    public Task<Result<LiveReplay?>> CurrentMatch(GuestIdentity who, CancellationToken ct) =>
        lobbies.Execute(who.Lobby, lobby => lobby.SeatOf(who.Player) != who.Seat
            ? Result<LiveReplay?>.Fail(LobbyErrors.NotInLobby)
            : Result<LiveReplay?>.Ok(playMatch.Current(lobby)), ct);

    /// <summary>
    /// Ön izleme (§8.32): kilit altında okunur (aynı anda gelen hamleyle çelişmesin), durum değişmez;
    /// kayıt yok, yayını hub yapar (sadece rakibe).
    /// </summary>
    public Task<Result<DraftPreview>> Preview(GuestIdentity who, ChampionId? champion, CancellationToken ct) =>
        lobbies.Execute(who.Lobby, lobby => lobby.SeatOf(who.Player) != who.Seat
            ? Result<DraftPreview>.Fail(LobbyErrors.NotInLobby)
            : lobby.Preview(who.Player, champion, clock.Now), ct);

    /// <summary>Oyuncunun bir bağlantısı açıldı (hub). Yeni durum: koltuk "bağlı" görünür.</summary>
    public Task<Result<LobbyUpdate>> Connect(GuestIdentity who, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.Connect(who.Player, now), ct);

    /// <summary>Oyuncunun bir bağlantısı kapandı. Son bağlantısıysa hükmen sayacı başlar.</summary>
    public Task<Result<LobbyUpdate>> Disconnect(GuestIdentity who, CancellationToken ct) =>
        Run(who, (lobby, now) => lobby.Disconnect(who.Player, now), ct);

    private async Task<Result<LobbyUpdate>> Run(GuestIdentity who, Func<Lobby, Instant, Result> act, CancellationToken ct)
    {
        var update = await lobbies.Execute(who.Lobby, lobby =>
        {
            // Token'daki koltuk lobideki gerçek koltukla aynı olmalı (GetLobby ile aynı kural).
            if (lobby.SeatOf(who.Player) != who.Seat)
                return Result<LobbyUpdate>.Fail(LobbyErrors.NotInLobby);

            // Saat kilidin içinde okunur: hamlelerin sırası ile zamanları çelişmez.
            var now = clock.Now;
            var result = act(lobby, now);
            if (result.IsFailure)
                return Result<LobbyUpdate>.Fail(result.Error!);

            // Görüntü maçtan sonra üretilir: skor, oynanan maç listesi ve açılan karar yayına girsin.
            var step = playMatch.Advance(lobby, now);
            return Result<LobbyUpdate>.Ok(new LobbyUpdate(LobbyView.Of(lobby, now, plans), step?.Finished, step?.Progress));
        }, ct);

        // Kayıt kilidin dışında (depo async); yayından önce: link yayınlandığında maç okunabilir olsun.
        // İptal edilemez: ct hamleyi yapanın bağlantısı; o tam bu anda koparsa oynanmış maç kaydedilmeden kalırdı.
        if (update is { IsSuccess: true, Value.Match: { } played })
            await matches.Save(played, CancellationToken.None);

        return update;
    }
}
