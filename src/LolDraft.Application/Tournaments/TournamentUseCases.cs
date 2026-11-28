using LolDraft.Application.Lobbies;
using LolDraft.Domain;

namespace LolDraft.Application.Tournaments;

// Turnuva (§8.69): açma, katılma, durum, maça girme ve saat tiki. Turnuva ile lobi kilitleri hiç iç içe alınmaz:
// önce biri okunur/yazılır, kilit bırakılır, sonra öteki.

/// <summary>
/// Turnuvaya giren oyuncunun bileti: turnuva kodu, koltuğu (0-3) ve koltuk anahtarı (ham; sadece istemcide durur,
/// turnuva özetini tutar). Anahtar hem "maçıma gir" hem sekme kapanınca geri dönüş içindir: token yok, anahtar yeter.
/// </summary>
public sealed record TournamentTicket(LobbyCode Code, int Seat, string Key);

/// <summary>Turnuvanın herkese aynı görüntüsü (link bilen görür; maç lobilerinin kodları görünmez).</summary>
public sealed record TournamentView(
    LobbyCode Code,
    SeriesFormat SemifinalFormat,
    SeriesFormat FinalFormat,
    bool Fearless,
    IReadOnlyList<TournamentSeatView> Seats,
    IReadOnlyList<PairingView> Pairings,
    int? Champion,
    bool Finished)
{
    public static TournamentView Of(Tournament t) => new(
        t.Code, t.SemifinalFormat, t.FinalFormat, t.Fearless,
        [.. t.Seats.Select(s => new TournamentSeatView(s.Index, s.Name))],
        [.. t.Pairings.Select(p => new PairingView(
            p.Round, p.SeatA, p.SeatB, p.Format, p.Lobby is not null, p.Progress?.Phase ?? PairingPhase.Waiting,
            p.Progress?.WinsA ?? 0, p.Progress?.WinsB ?? 0, p.Winner, p.IsVoid, p.Progress?.Games ?? []))],
        t.Champion,
        t.IsFinished);
}

public sealed record TournamentSeatView(int Index, TeamName? Name);

/// <param name="Opened">Lobisi açıldı mı (oyuncular maçına girebilir).</param>
/// <param name="WinsA">İlk koltuğun (SeatA) galibiyeti.</param>
/// <param name="Winner">Kazanan turnuva koltuğu.</param>
public sealed record PairingView(
    TournamentRound Round, int SeatA, int SeatB, SeriesFormat Format, bool Opened, PairingPhase Phase, int WinsA,
    int WinsB, int? Winner, bool Void, IReadOnlyList<MatchId> Games);

/// <summary>Turnuva açar: açan koltuk 0'a oturur.</summary>
public sealed class CreateTournament(
    ITournamentRepository tournaments, IChampionCatalog catalog, ISecureRandom random, IClock clock, LobbyCapacity capacity)
{
    /// <summary>Bir istemcinin aynı anda açık tutabileceği turnuva sayısı (lobi sınırının turnuva karşılığı).</summary>
    public const int MaxOpenPerClient = 2;

    public static readonly Error TooManyTournaments =
        new("too_many_tournaments", $"Aynı anda en fazla {MaxOpenPerClient} açık turnuvan olabilir (biten turnuva 30 dk açık kalır).");

    public async Task<Result<TournamentTicket>> Handle(
        SeriesFormat semifinal, SeriesFormat final, bool fearless, string client, CancellationToken ct, TeamName? name = null)
    {
        var code = LobbyCode.FromBytes(random.Bytes(LobbyCode.ByteLength));
        var host = PlayerId.FromBytes(random.Bytes(PlayerId.ByteLength));
        var (key, hash) = RejoinSecrets.New(random);

        var tournament = Tournament.Create(code, semifinal, final, fearless, catalog.All, host, hash, clock.Now, name);
        if (tournament.IsFailure)
            return Result<TournamentTicket>.Fail(tournament.Error!);

        // Turnuva en çok 3 lobi açar; toplam tavanın dörtte biri turnuvaya yeter.
        var added = await tournaments.TryAdd(tournament.Value, client, MaxOpenPerClient, capacity.MaxOpenLobbies / 4, ct);
        if (added != LobbyAddResult.Added)
            return Result<TournamentTicket>.Fail(added == LobbyAddResult.ServerFull ? CreateLobby.ServerBusy : TooManyTournaments);

        return Result<TournamentTicket>.Ok(new TournamentTicket(code, 0, key));
    }
}

/// <summary>Davet linkiyle turnuvaya katılır. 4. kişi girince kura çekilir (Domain).</summary>
public sealed class JoinTournament(ITournamentRepository tournaments, ISecureRandom random, IDraftRandom draw)
{
    public async Task<Result<TournamentTicket>> Handle(LobbyCode code, CancellationToken ct, TeamName? name = null)
    {
        var player = PlayerId.FromBytes(random.Bytes(PlayerId.ByteLength));
        var (key, hash) = RejoinSecrets.New(random);
        var seat = await tournaments.Execute(code, t => t.Join(player, hash, draw, name), ct);
        return seat.IsSuccess
            ? Result<TournamentTicket>.Ok(new TournamentTicket(code, seat.Value, key))
            : Result<TournamentTicket>.Fail(seat.Error!);
    }
}

/// <summary>Turnuvanın görüntüsü (istemci birkaç saniyede bir sorar).</summary>
public sealed class GetTournament(ITournamentRepository tournaments)
{
    public Task<Result<TournamentView>> Handle(LobbyCode code, CancellationToken ct) =>
        tournaments.Execute(code, t => Result<TournamentView>.Ok(TournamentView.Of(t)), ct);
}

/// <summary>
/// Oyuncu koltuk anahtarıyla maçına girer: eşleşmesinin lobisi için sıradan bir lobi bileti (token + lobi koltuk
/// anahtarı; önceki lobi anahtarı geçersiz olur). <c>pairing</c> verilirse o eşleşme (oyuncu yarı finalinin son maçını
/// izlerken final açılırsa yarı finalde kalır), verilmezse en son açılanı. Eşleşmede değilse ya da lobi kapandıysa no_match.
/// </summary>
public sealed class EnterTournamentMatch(
    ITournamentRepository tournaments, ILobbyRepository lobbies, ISecureRandom random, IGuestTokenService tokens)
{
    public async Task<Result<LobbyTicket>> Handle(LobbyCode code, string? key, CancellationToken ct, int? pairing = null)
    {
        if (RejoinSecrets.KeyOf(key) is not { } presented)
            return Result<LobbyTicket>.Fail(TournamentErrors.NotInTournament);

        var seat = await tournaments.Execute(code, t =>
        {
            if (t.SeatOf(presented) is not { } index)
                return Result<(PlayerId, LobbyCode, TeamSlot)>.Fail(TournamentErrors.NotInTournament);
            var chosen = pairing ?? t.CurrentPairingOf(index);
            if (chosen is not { } i || i < 0 || i >= t.Pairings.Count || !t.Pairings[i].Has(index) || t.Pairings[i].Lobby is null)
                return Result<(PlayerId, LobbyCode, TeamSlot)>.Fail(TournamentErrors.NoMatch);

            var p = t.Pairings[i];
            return Result<(PlayerId, LobbyCode, TeamSlot)>.Ok((t.Seats[index].Player, p.Lobby!.Value, p.SlotOf(index)));
        }, ct);
        if (seat.IsFailure)
            return Result<LobbyTicket>.Fail(seat.Error!);

        var (player, lobby, slot) = seat.Value;
        var (rejoinToken, rejoinKey) = RejoinSecrets.New(random);
        var assigned = await lobbies.Execute(lobby, l => l.AssignRejoinKey(player, rejoinKey).IsSuccess
            ? Result<bool>.Ok(true)
            : Result<bool>.Fail(TournamentErrors.NoMatch), ct);
        if (assigned.IsFailure)
            return Result<LobbyTicket>.Fail(TournamentErrors.NoMatch);

        var identity = new GuestIdentity(player, lobby, slot);
        return Result<LobbyTicket>.Ok(new LobbyTicket(identity, tokens.Issue(identity), rejoinToken));
    }
}

/// <summary>
/// Turnuva saati (lobi saatinin tikinde, lobilerden sonra): kapanması gerekeni kapatır, lobisi açılmamış eşleşmeye lobi
/// açar (iki oyuncu baştan oturur), açık eşleşmelerin lobisinden durumu alıp turnuvaya bildirir; lobisi kazanansız
/// kapanan eşleşme geçersiz olur. Yayın yok: istemci turnuvayı sorar.
/// </summary>
public sealed class AdvanceTournaments(
    ITournamentRepository tournaments, ILobbyRepository lobbies, IChampionCatalog catalog, ISecureRandom random,
    IClock clock, LobbyCapacity capacity)
{
    // Turnuvanın lobileri açanın IP sınırına sayılmaz; turnuva başına en çok 3 (iki yarı final + final).
    private const int LobbiesPerTournament = 3;

    public async Task Handle(CancellationToken ct)
    {
        foreach (var code in tournaments.Codes())
        {
            // 1) Turnuvanın kilidi: kapanış ve yapılacak işlerin listesi (lobi açılacak / sorulacak eşleşmeler).
            var plan = await tournaments.Execute(code, t =>
            {
                if (t.ShouldClose(clock.Now))
                {
                    tournaments.Remove(code);
                    return Result<List<Work>>.Ok([]);
                }

                var work = new List<Work>();
                for (var i = 0; i < t.Pairings.Count; i++)
                {
                    var p = t.Pairings[i];
                    if (p.IsDecided)
                        continue;
                    work.Add(new Work(i, p.Lobby, p.Format, t.Fearless,
                        (t.Seats[p.SeatA].Player, t.Seats[p.SeatA].Name), (t.Seats[p.SeatB].Player, t.Seats[p.SeatB].Name)));
                }

                return Result<List<Work>>.Ok(work);
            }, ct);
            if (plan.IsFailure)
                continue;

            // 2) Lobi kilitleri: lobiyi aç ya da durumunu oku (turnuva kilidi bırakıldı).
            foreach (var work in plan.Value)
            {
                if (work.Lobby is { } lobby)
                {
                    var progress = await lobbies.Execute(lobby, l => Result<PairingProgress>.Ok(ProgressOf(l)), ct);
                    var now = clock.Now;
                    await tournaments.Execute(code, t =>
                    {
                        if (progress.IsSuccess)
                            t.Report(work.Pairing, progress.Value, now);
                        else
                            t.Void(work.Pairing, now);
                        return Result<bool>.Ok(true);
                    }, ct);
                }
                else
                {
                    var opened = await Open(code, work, ct);
                    if (opened is { } newLobby)
                        await tournaments.Execute(code, t => Result<bool>.Ok(t.AttachLobby(work.Pairing, newLobby).IsSuccess), ct);
                }
            }
        }
    }

    // Eşleşmenin lobisi: ilk koltuk A, ikincisi B; ilk mavi yazı tura.
    private async Task<LobbyCode?> Open(LobbyCode tournament, Work work, CancellationToken ct)
    {
        var code = LobbyCode.FromBytes(random.Bytes(LobbyCode.ByteLength));
        var firstBlue = random.Bytes(1)[0] % 2 == 0 ? TeamSlot.A : TeamSlot.B;
        var lobby = Lobby.CreateForTournament(code, work.A, work.B, work.Format, work.Fearless, catalog.All, firstBlue, clock.Now);
        if (lobby.IsFailure)
            return null;

        var added = await lobbies.TryAdd(lobby.Value, $"tournament:{tournament.Value}", LobbiesPerTournament,
            capacity.MaxOpenLobbies, ct);
        return added == LobbyAddResult.Added ? code : null;
    }

    // Lobinin durumu → ağaçtaki aşama ve skor.
    internal static PairingProgress ProgressOf(Lobby lobby)
    {
        var series = lobby.Series;
        var phase = series.IsFinished ? PairingPhase.Finished
            : series.Live is not null ? PairingPhase.Match
            : series.CurrentDraft is not null ? PairingPhase.Draft
            : PairingPhase.Waiting;
        return new PairingProgress(phase, series.Wins(TeamSlot.A), series.Wins(TeamSlot.B), series.Winner,
            [.. series.Games.Select(g => g.Match)]);
    }

    private sealed record Work(
        int Pairing, LobbyCode? Lobby, SeriesFormat Format, bool Fearless, (PlayerId, TeamName?) A, (PlayerId, TeamName?) B);
}
