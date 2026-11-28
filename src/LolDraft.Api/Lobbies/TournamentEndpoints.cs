using System.Text.Json;
using LolDraft.Api.Middleware;
using LolDraft.Application.Tournaments;
using LolDraft.Domain;

namespace LolDraft.Api.Lobbies;

/// <summary>
/// Turnuva uç noktaları (§8.69). Token yok: oyuncunun kimliği koltuk anahtarı (ham, 43 karakter; sunucu özetini tutar).
/// Görüntü kodu bilen herkese açık (davet linki gibi); maça girmek anahtar ister ve sıradan bir lobi bileti döndürür.
/// </summary>
internal static class TournamentEndpoints
{
    private static readonly Error InvalidFormat = new("invalid_format", "Seri formatı bo1, bo3 ya da bo5 olmalı.");
    private static readonly Error InvalidBody = new("invalid_body", "İstek gövdesi okunamadı.");

    public static void MapTournamentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/tournaments", Create);
        app.MapPost("/api/tournaments/{code}/join", Join);
        app.MapGet("/api/tournaments/{code}", Get);
        app.MapPost("/api/tournaments/{code}/enter", Enter);
    }

    private static async Task<IResult> Create(
        CreateTournamentRequest request, HttpRequest http, CreateTournament create, CancellationToken ct)
    {
        if (Names.ParseFormat(request.Semifinal) is not { } semifinal || Names.ParseFormat(request.Final) is not { } final)
            return ApiErrors.Failure(InvalidFormat);
        var name = OptionalName(request.Name);
        if (name.IsFailure)
            return ApiErrors.Failure(name.Error!);

        var ticket = await create.Handle(semifinal, final, request.Fearless, ClientKey(http), ct, name.Value);
        return ticket.IsSuccess ? Results.Ok(TournamentTicketResponse.Of(ticket.Value)) : ApiErrors.Failure(ticket.Error!);
    }

    private static async Task<IResult> Join(string code, HttpRequest http, JoinTournament join, CancellationToken ct)
    {
        if (LobbyCode.Create(code) is not { IsSuccess: true } parsed)
            return ApiErrors.Failure(TournamentErrors.NotFound);

        JoinBody? body = null;
        if (http.HasJsonContentType() && http.ContentLength is not 0)
        {
            try
            {
                body = await http.ReadFromJsonAsync<JoinBody>(ct);
            }
            catch (JsonException)
            {
                return ApiErrors.Failure(InvalidBody);
            }
        }

        var name = OptionalName(body?.Name);
        if (name.IsFailure)
            return ApiErrors.Failure(name.Error!);

        var ticket = await join.Handle(parsed.Value, ct, name.Value);
        return ticket.IsSuccess ? Results.Ok(TournamentTicketResponse.Of(ticket.Value)) : ApiErrors.Failure(ticket.Error!);
    }

    private static async Task<IResult> Get(string code, GetTournament get, CancellationToken ct)
    {
        if (LobbyCode.Create(code) is not { IsSuccess: true } parsed)
            return ApiErrors.Failure(TournamentErrors.NotFound);

        var view = await get.Handle(parsed.Value, ct);
        return view.IsSuccess ? Results.Ok(TournamentDto.Of(view.Value)) : ApiErrors.Failure(view.Error!);
    }

    private static async Task<IResult> Enter(string code, EnterRequest request, EnterTournamentMatch enter, CancellationToken ct)
    {
        if (LobbyCode.Create(code) is not { IsSuccess: true } parsed)
            return ApiErrors.Failure(TournamentErrors.NotFound);

        var ticket = await enter.Handle(parsed.Value, request.Key, ct, request.Pairing);
        return ticket.IsSuccess
            ? Results.Ok(LobbyEndpoints.TicketResponse.Of(ticket.Value))
            : ApiErrors.Failure(ticket.Error!);
    }

    private static Result<TeamName?> OptionalName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Result<TeamName?>.Ok(null);

        var name = TeamName.Create(value);
        return name.IsSuccess ? Result<TeamName?>.Ok(name.Value) : Result<TeamName?>.Fail(name.Error!);
    }

    private static string ClientKey(HttpRequest http) =>
        http.Headers[GatewayOnlyMiddleware.ClientIpHeader] is [{ Length: > 0 } ip] ? ip : "unknown";

    internal sealed record CreateTournamentRequest(string? Semifinal, string? Final, bool Fearless, string? Name = null);

    internal sealed record JoinBody(string? Name);

    /// <param name="Pairing">Girilecek eşleşmenin sırası (0, 1 yarı finaller, 2 final); yoksa en son açılan.</param>
    internal sealed record EnterRequest(string? Key, int? Pairing = null);

    internal sealed record TournamentTicketResponse(string Code, int Seat, string Key)
    {
        public static TournamentTicketResponse Of(TournamentTicket ticket) => new(ticket.Code.Value, ticket.Seat, ticket.Key);
    }
}

/// <summary>Turnuvanın görüntüsü (JSON sözleşmesi).</summary>
internal sealed record TournamentDto(
    string Code, string Semifinal, string Final, bool Fearless, TournamentSeatDto[] Seats, PairingDto[] Pairings,
    int? Champion, bool Finished)
{
    public static TournamentDto Of(TournamentView view) => new(
        view.Code.Value,
        Names.Format(view.SemifinalFormat),
        Names.Format(view.FinalFormat),
        view.Fearless,
        [.. view.Seats.Select(s => new TournamentSeatDto(s.Index, s.Name?.Value))],
        [.. view.Pairings.Select(PairingDto.Of)],
        view.Champion,
        view.Finished);
}

internal sealed record TournamentSeatDto(int Index, string? Name);

/// <summary>Eşleşme: tur ("semifinal" / "final"), koltuklar, format, aşama, skor, kazanan, maç kimlikleri.</summary>
internal sealed record PairingDto(
    string Round, int SeatA, int SeatB, string Format, bool Opened, string Phase, int WinsA, int WinsB, int? Winner,
    bool Void, string[] Games)
{
    public static PairingDto Of(PairingView p) => new(
        p.Round == TournamentRound.Final ? "final" : "semifinal",
        p.SeatA,
        p.SeatB,
        Names.Format(p.Format),
        p.Opened,
        p.Phase switch
        {
            PairingPhase.Draft => "draft",
            PairingPhase.Match => "match",
            PairingPhase.Finished => "finished",
            _ => "waiting",
        },
        p.WinsA,
        p.WinsB,
        p.Winner,
        p.Void,
        [.. p.Games.Select(g => g.Value)]);
}
