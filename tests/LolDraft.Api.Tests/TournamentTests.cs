using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LolDraft.Api.Middleware;
using LolDraft.Application;
using LolDraft.Domain;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace LolDraft.Api.Tests;

/// <summary>
/// Turnuva uçtan uca (§8.69): açma, 3 katılma ve kura, eşleşme lobilerinin açılması, maça girme, hükmen biten yarı
/// finaller, final ve şampiyon. Saat elle ilerler; lobi saati (turnuva tiki dahil) gerçek servis.
/// </summary>
public sealed class TournamentTests : IAsyncDisposable
{
    private const string Secret = "test-gateway-secret-0123456789abcdef";
    private const string SigningKey = "test-jwt-signing-key-0123456789abcdefghij";

    // 5 dk geriden başlar: token bu saatle imzalanır, doğrulama gerçek saate bakar. Test saati iki kez 2 dk ilerler;
    // gerçeğin önüne geçerse token "henüz geçerli değil" olurdu (LobbyClockTests'teki not).
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow - TimeSpan.FromMinutes(5));
    private readonly WebApplicationFactory<GatewayOnlyMiddleware> _factory;
    private readonly HttpClient _client;
    private readonly List<HubConnection> _connections = [];

    public TournamentTests()
    {
        _factory = new WebApplicationFactory<GatewayOnlyMiddleware>().WithWebHostBuilder(host => host
            .UseSetting("GATEWAY_SECRET", Secret)
            .UseSetting("JWT_SIGNING_KEY", SigningKey)
            .ConfigureTestServices(services => services.AddSingleton<IClock>(_clock)));
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Add(GatewayOnlyMiddleware.HeaderName, Secret);
    }

    [Fact]
    public async Task Kura_eslesme_lobileri_ve_maca_girme()
    {
        var (code, tickets) = await FullTournament();
        Assert.Equal([0, 1, 2, 3], tickets.Select(t => t.Seat));
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync($"/api/tournaments/{code}/join", null)).StatusCode);

        var state = await WaitTournament(code, s => Pairings(s).All(p => p.GetProperty("opened").GetBoolean()));
        Assert.Equal("bo1", state.GetProperty("semifinal").GetString());
        Assert.Equal("bo3", state.GetProperty("final").GetString());
        Assert.Equal("Ali", state.GetProperty("seats")[0].GetProperty("name").GetString());
        var semis = Pairings(state).ToList();
        Assert.Equal(2, semis.Count);
        Assert.All(semis, p => Assert.Equal("semifinal", p.GetProperty("round").GetString()));
        // Kura dört koltuğu ikiye böler.
        Assert.Equal([0, 1, 2, 3], semis.SelectMany(p => new[] { p.GetProperty("seatA").GetInt32(), p.GetProperty("seatB").GetInt32() }).Order());

        // Maça giriş: eşleşmenin iki oyuncusu aynı lobiye, ilk koltuk A, ikincisi B.
        var first = semis[0];
        var a = await Enter(code, tickets[first.GetProperty("seatA").GetInt32()]);
        var b = await Enter(code, tickets[first.GetProperty("seatB").GetInt32()]);
        Assert.Equal(a.Code, b.Code);
        Assert.Equal(("A", "B"), (a.Seat, b.Seat));
        Assert.Equal(a.Code, new JsonWebToken(a.Token).GetClaim("lobby").Value);

        var lobby = await GetLobby(a);
        Assert.True(lobby.GetProperty("isFull").GetBoolean());

        // Yanlış anahtar ve olmayan turnuva.
        var wrong = await _client.PostAsJsonAsync($"/api/tournaments/{code}/enter", new { key = new string('x', 43) });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/tournaments/{new string('A', 22)}")).StatusCode);
    }

    // Gelmeyen 2 dk sonra hükmen kaybeder: her eşleşmede ilk koltuk bağlanır, ikincisi gelmez. Yarı finaller biter,
    // final açılır (kazananlarla), final de aynı yolla biter: şampiyon.
    [Fact]
    public async Task Yari_finaller_ve_final_hukmen_biter_sampiyon_belli_olur()
    {
        var (code, tickets) = await FullTournament();
        var state = await WaitTournament(code, s => Pairings(s).All(p => p.GetProperty("opened").GetBoolean()));

        var winners = new List<int>();
        foreach (var semi in Pairings(state))
        {
            var seat = semi.GetProperty("seatA").GetInt32();
            await Connect((await Enter(code, tickets[seat])).Token);
            winners.Add(seat);
        }

        _clock.Advance(Lobby.ForfeitAfter);
        state = await WaitTournament(code, s => Pairings(s).Count() == 3 && Pairings(s).Last().GetProperty("opened").GetBoolean());
        var final = Pairings(state).Last();
        Assert.Equal("final", final.GetProperty("round").GetString());
        Assert.Equal("bo3", final.GetProperty("format").GetString());
        Assert.Equal(winners, [final.GetProperty("seatA").GetInt32(), final.GetProperty("seatB").GetInt32()]);
        Assert.All(Pairings(state).Take(2), p => Assert.Equal("finished", p.GetProperty("phase").GetString()));

        // Finale giren yeni lobiye gider; yarı finalin lobisi değil.
        var champion = final.GetProperty("seatA").GetInt32();
        var finalTicket = await Enter(code, tickets[champion]);
        await Connect(finalTicket.Token);
        _clock.Advance(Lobby.ForfeitAfter);

        state = await WaitTournament(code, s => s.GetProperty("finished").GetBoolean());
        Assert.Equal(champion, state.GetProperty("champion").GetInt32());

        // Finalist yarı finaline de girebilir (son maçını izlerken final açılırsa orada kalır); elenen finale giremez.
        var semiOfChampion = Pairings(state).ToList().FindIndex(p => p.GetProperty("seatA").GetInt32() == champion);
        var semiTicket = await EnterPairing(code, tickets[champion], semiOfChampion);
        Assert.NotEqual(finalTicket.Code, semiTicket.Code);
        var eliminated = Enumerable.Range(0, 4).First(s => !winners.Contains(s));
        var refused = await _client.PostAsJsonAsync($"/api/tournaments/{code}/enter", new { key = tickets[eliminated].Key, pairing = 2 });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
            await connection.DisposeAsync();
        await _factory.DisposeAsync();
    }

    private async Task<(string Code, List<TournamentTicket> Tickets)> FullTournament()
    {
        var host = (await (await _client.PostAsJsonAsync("/api/tournaments",
            new { semifinal = "bo1", final = "bo3", fearless = false, name = "Ali" })).Content.ReadFromJsonAsync<TournamentTicket>())!;
        var tickets = new List<TournamentTicket> { host };
        for (var i = 0; i < 3; i++)
        {
            var response = await _client.PostAsync($"/api/tournaments/{host.Code}/join", null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            tickets.Add((await response.Content.ReadFromJsonAsync<TournamentTicket>())!);
        }

        return (host.Code, tickets);
    }

    private async Task<LobbyTicket> Enter(string code, TournamentTicket ticket)
    {
        var response = await _client.PostAsJsonAsync($"/api/tournaments/{code}/enter", new { key = ticket.Key });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LobbyTicket>())!;
    }

    private async Task<LobbyTicket> EnterPairing(string code, TournamentTicket ticket, int pairing)
    {
        var response = await _client.PostAsJsonAsync($"/api/tournaments/{code}/enter", new { key = ticket.Key, pairing });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LobbyTicket>())!;
    }

    private async Task<JsonElement> GetLobby(LobbyTicket ticket)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/lobbies/{ticket.Code}");
        request.Headers.Authorization = new("Bearer", ticket.Token);
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("lobby");
    }

    private async Task<JsonElement> WaitTournament(string code, Func<JsonElement, bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (true)
        {
            var state = await _client.GetFromJsonAsync<JsonElement>($"/api/tournaments/{code}");
            if (condition(state))
                return state;
            Assert.True(DateTime.UtcNow < deadline, "Beklenen turnuva durumu 5 sn içinde oluşmadı.");
            await Task.Delay(50);
        }
    }

    private async Task Connect(string token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, "hubs/draft"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Headers[GatewayOnlyMiddleware.HeaderName] = Secret;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        _connections.Add(connection);
        await connection.StartAsync();
    }

    private static IEnumerable<JsonElement> Pairings(JsonElement state) => state.GetProperty("pairings").EnumerateArray();

    private sealed record TournamentTicket(string Code, int Seat, string Key);

    private sealed record LobbyTicket(string Code, string Seat, string Token, string RejoinToken);

    private sealed class ManualClock(DateTimeOffset start) : IClock
    {
        private long _ticks = start.UtcTicks;

        public Instant Now => new(new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero));

        public void Advance(TimeSpan span) => Interlocked.Add(ref _ticks, span.Ticks);
    }
}
