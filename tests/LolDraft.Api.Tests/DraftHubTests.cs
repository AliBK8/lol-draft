using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using LolDraft.Api.Middleware;
using LolDraft.Application;
using LolDraft.Domain;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace LolDraft.Api.Tests;

/// <summary>
/// Canlı draft hub'ı (DESIGN.md §8.7), gerçek SignalR istemcisiyle. Bağlantı long polling: test sunucusu
/// WebSocket'i ayrıca kurmayı ister, mesajlaşma ve yetki iki taşımada da aynı.
/// </summary>
public sealed class DraftHubTests : IAsyncDisposable
{
    private const string Secret = "test-gateway-secret-0123456789abcdef";
    private const string SigningKey = "test-jwt-signing-key-0123456789abcdefghij";

    private readonly WebApplicationFactory<GatewayOnlyMiddleware> _factory = new WebApplicationFactory<GatewayOnlyMiddleware>()
        .WithWebHostBuilder(host => host.UseSetting("GATEWAY_SECRET", Secret).UseSetting("JWT_SIGNING_KEY", SigningKey));

    private readonly List<HubConnection> _connections = [];

    [Fact]
    public async Task Baglaninca_lobinin_guncel_durumu_gelir()
    {
        var host = await CreateLobby();
        var player = await Connect(host.Token);

        var state = await player.Next();

        Assert.Equal(host.Code, state.GetProperty("code").GetString());
        Assert.False(state.GetProperty("isFull").GetBoolean());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("draft").ValueKind);
    }

    [Fact]
    public async Task Iki_oyuncu_hazir_olunca_draft_baslar_ve_ikisine_de_yayinlanir()
    {
        var (host, guest) = await TwoPlayers();

        Assert.True((await host.Invoke("Ready")).Ok);
        var afterHostReady = await guest.Next();
        Assert.Equal(["A"], Strings(afterHostReady.GetProperty("ready")));

        Assert.True((await guest.Invoke("Ready")).Ok);
        var hostReady = await host.Next();   // host'un kendi hazırı
        var started = await host.Next();

        // Her yayın sürüm taşır ve sonraki durum daha büyük sürümle gelir (istemci eskiyi buna bakarak atar).
        Assert.True(started.GetProperty("revision").GetInt64() > hostReady.GetProperty("revision").GetInt64());

        var draft = started.GetProperty("draft");
        Assert.Equal("ban1", draft.GetProperty("phase").GetString());
        Assert.Equal("blue", draft.GetProperty("turn").GetString());
        Assert.Equal("ban", draft.GetProperty("step").GetString());

        // Geri sayım: bitiş anı − sunucu saati = 30 sn.
        var deadline = draft.GetProperty("deadline").GetDateTimeOffset();
        var serverNow = started.GetProperty("serverNow").GetDateTimeOffset();
        Assert.Equal(TimeSpan.FromSeconds(30), deadline - serverNow);
    }

    [Fact]
    public async Task Sirasi_gelen_ban_lar_rakip_aninda_gorur()
    {
        var (_, _, blue, red) = await StartedDraft();

        var result = await blue.Invoke("Ban", "zed");

        Assert.True(result.Ok);
        var seenByRed = await red.Last();
        var action = seenByRed.GetProperty("draft").GetProperty("actions")[0];
        Assert.Equal("blue", action.GetProperty("side").GetString());
        Assert.Equal("ban", action.GetProperty("kind").GetString());
        Assert.Equal("zed", action.GetProperty("champion").GetString());
        Assert.Equal("red", seenByRed.GetProperty("draft").GetProperty("turn").GetString());
    }

    [Fact]
    public async Task Sirasi_olmayanin_hamlesi_reddedilir_ve_yayinlanmaz()
    {
        var (_, _, blue, red) = await StartedDraft();
        var before = blue.Received;

        var result = await red.Invoke("Ban", "zed");

        Assert.False(result.Ok);
        Assert.Equal("not_your_turn", result.Error);
        await Task.Delay(100);
        Assert.Equal(before, blue.Received);
    }

    [Fact]
    public async Task Ban_yok_bos_ban_olarak_yazilir_ve_rakip_gorur()
    {
        var (_, _, blue, red) = await StartedDraft();

        var result = await blue.Invoke("SkipBan");

        Assert.True(result.Ok, result.Error);
        var seenByRed = await red.Last();
        var action = seenByRed.GetProperty("draft").GetProperty("actions")[0];
        Assert.Equal("ban", action.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, action.GetProperty("champion").ValueKind);
        Assert.False(action.GetProperty("byTimeout").GetBoolean());
        Assert.Equal("red", seenByRed.GetProperty("draft").GetProperty("turn").GetString());
    }

    [Fact]
    public async Task On_izleme_sadece_rakibe_gider_durum_yayinlanmaz()
    {
        var (_, _, blue, red) = await StartedDraft();
        var updatesBefore = red.Received;

        var result = await blue.Preview("zed");

        Assert.True(result.Ok, result.Error);
        var seen = await red.NextPreview();
        Assert.Equal("blue", seen.GetProperty("side").GetString());
        Assert.Equal(0, seen.GetProperty("step").GetInt32());
        Assert.Equal("zed", seen.GetProperty("champion").GetString());
        // Gönderen kendi ön izlemesini geri almaz; hamle olmadığı için LobbyUpdated da gitmez.
        await Task.Delay(150);
        Assert.Equal(0, blue.Previews);
        Assert.Equal(updatesBefore, red.Received);
    }

    [Fact]
    public async Task On_izleme_temizlenince_rakip_bos_gorur()
    {
        var (_, _, blue, red) = await StartedDraft();

        await blue.Preview("zed");
        await red.NextPreview();
        await blue.Preview(null);

        var cleared = await red.NextPreview();
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("champion").ValueKind);
    }

    [Fact]
    public async Task Sirasi_olmayanin_on_izlemesi_reddedilir_ve_gitmez()
    {
        var (_, _, blue, red) = await StartedDraft();

        var result = await red.Preview("zed");

        Assert.Equal("not_your_turn", result.Error);
        await Task.Delay(150);
        Assert.Equal(0, blue.Previews);
    }

    [Theory]
    [InlineData("Zed", "invalid_champion_id")]
    [InlineData("olmayan", "not_in_pool")]
    public async Task Gecersiz_sampiyon_reddedilir(string champion, string error)
    {
        var (_, _, blue, _) = await StartedDraft();

        var result = await blue.Invoke("Ban", champion);

        Assert.Equal(error, result.Error);
    }

    [Fact]
    public async Task Ayni_hamle_kimligi_iki_kez_gelirse_bir_kez_uygulanir()
    {
        var (_, _, blue, _) = await StartedDraft();
        var actionId = Guid.NewGuid();

        Assert.True((await blue.Invoke("Ban", "zed", actionId)).Ok);
        Assert.True((await blue.Invoke("Ban", "zed", actionId)).Ok);

        var actions = (await blue.Last()).GetProperty("draft").GetProperty("actions");
        Assert.Equal(1, actions.GetArrayLength());
    }

    [Fact]
    public async Task Bos_hamle_kimligi_reddedilir()
    {
        var (_, _, blue, _) = await StartedDraft();

        Assert.Equal("invalid_action_id", (await blue.Invoke("Ban", "zed", Guid.Empty)).Error);
    }

    [Fact]
    public async Task Tokensiz_baglanti_kurulamaz()
    {
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Connect(token: null).AsTask());
    }

    [Fact]
    public async Task Rakip_baglaninca_ve_kopunca_ev_sahibi_gorur()
    {
        var host = await CreateLobby();
        var guestTicket = await JoinLobby(host.Code);
        var hostPlayer = await Connect(host.Token);
        await hostPlayer.Last();

        var guest = await Connect(guestTicket.Token);
        var connected = await hostPlayer.Last();
        Assert.True(Seat(connected, "B").GetProperty("connected").GetBoolean());

        await guest.Disconnect();
        var left = await hostPlayer.Next();
        var seat = Seat(left, "B");
        Assert.False(seat.GetProperty("connected").GetBoolean());
        Assert.Equal(JsonValueKind.String, seat.GetProperty("absentSince").ValueKind);
    }

    [Fact]
    public async Task Bozuk_tokenla_baglanti_kurulamaz()
    {
        var host = await CreateLobby();
        var tampered = host.Token[..^1] + (host.Token[^1] == 'A' ? 'B' : 'A');

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Connect(tampered).AsTask());
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
            await connection.DisposeAsync();
        await _factory.DisposeAsync();
    }

    // --- Yardımcılar ---

    // --- Maç (4f-1) ---

    [Fact]
    public async Task Draft_bitince_mac_oynanir_ikisine_de_yayinlanir_ve_tekrar_izlenebilir()
    {
        var (host, guest, blue, red) = await StartedDraft();

        await PlayDraft(blue, red);
        Assert.True((await blue.Invoke("LockLineup")).Ok);
        await Task.Delay(220);
        Assert.True((await red.Invoke("LockLineup")).Ok);

        // İkinci kilit plan fazını açar (DESIGN.md §4.10): iki takımın her plana uyumu durumda.
        var planning = (await host.Last()).GetProperty("draft");
        Assert.Equal("plan", planning.GetProperty("phase").GetString());
        Assert.Equal(7, planning.GetProperty("bluePlanFits").EnumerateObject().Count());
        Assert.Contains(planning.GetProperty("redPlanFits").GetProperty("dragonLate").GetString(), new[] { "good", "neutral", "poor" });

        await Task.Delay(220);
        Assert.Equal("invalid_plan", (await red.Invoke("ChoosePlan", "yokboyle")).Error);

        // Kilidi açıp değiştirme (§8.58): önce erken baskı, kilidi aç (rakip "seçiyor"a dönüşü görür), sonra ejder & late.
        Assert.True((await blue.Invoke("ChoosePlan", "earlyPressure")).Ok);
        await guest.Until(s => s.GetProperty("draft").GetProperty("bluePlanChosen").GetBoolean());
        await Task.Delay(220);
        Assert.True((await blue.Invoke("UnlockPlan")).Ok);
        await guest.Until(s => !s.GetProperty("draft").GetProperty("bluePlanChosen").GetBoolean());
        await Task.Delay(220);
        Assert.Equal("plan_not_chosen", (await blue.Invoke("UnlockPlan")).Error);
        await Task.Delay(220);
        Assert.True((await blue.Invoke("ChoosePlan", "dragonLate")).Ok);

        // Gizli: rakip sadece "seçti"yi görür, hangi plan olduğu durumun hiçbir yerinde yok.
        var chosen = await guest.Last();
        Assert.True(chosen.GetProperty("draft").GetProperty("bluePlanChosen").GetBoolean());
        Assert.False(chosen.GetProperty("draft").GetProperty("redPlanChosen").GetBoolean());
        Assert.DoesNotContain("\"dragonLate\"", chosen.GetProperty("draft").GetRawText().Replace("\"dragonLate\":", ""));

        await Task.Delay(220);
        Assert.True((await red.Invoke("ChoosePlan", "split")).Ok);

        // İkinci plan draft'ı bitirir, maç aynı istekte oynanmaya başlar: karar anlarında durur (DESIGN.md §4.10 ②),
        // iki taraf seçince sürer; sonunda ikisine de aynı maç gider.
        var (match, _) = await PlayDecisions(host, guest, blue, red);
        var plans = match.GetProperty("plans");
        Assert.Equal("dragonLate", plans.GetProperty("blue").GetProperty("plan").GetString());
        Assert.Equal("split", plans.GetProperty("red").GetProperty("plan").GetString());
        var seenByGuest = await guest.NextMatch();
        var id = match.GetProperty("id").GetString()!;
        Assert.Equal(id, seenByGuest.GetProperty("id").GetString());
        Assert.Equal(1, match.GetProperty("gameNumber").GetInt32());
        Assert.Equal(2, match.GetProperty("version").GetInt32());   // sözleşme sürümü (DESIGN.md §8.16; 2: iz, §17)
        // İz (§17.8): 10 şampiyon, her biri üste ışınlanarak başlar ([t0, t1, from, to, f0, f1]).
        var tracks = match.GetProperty("tracks");
        Assert.Equal(10, tracks.EnumerateObject().Count());
        foreach (var track in tracks.EnumerateObject())
            Assert.EndsWith("-base", track.Value[0][2].GetString());

        var events = match.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal("nexus", events[^1].GetProperty("type").GetString());
        Assert.Contains(events, e => e.GetProperty("type").GetString() == "kill");
        Assert.Equal(10, match.GetProperty("goldFrames")[0].GetProperty("champions").GetArrayLength());
        var winner = match.GetProperty("end").GetProperty("winner").GetString();
        Assert.Contains(winner, new[] { "blue", "red" });
        // Seed istemciye hiç gitmez (DESIGN.md §8.6).
        Assert.False(match.TryGetProperty("seed", out _));

        // Skor ve oynanan maç lobi durumunda: kazanan renk o maçın mavisine göre koltuğa çevrilir.
        var state = await host.Last();
        var game = Assert.Single(state.GetProperty("games").EnumerateArray().ToList());
        Assert.Equal(id, game.GetProperty("match").GetString());
        var blueSeat = match.GetProperty("blueTeam").GetString();
        var winnerSeat = winner == "blue" ? blueSeat : (blueSeat == "A" ? "B" : "A");
        Assert.Equal(winnerSeat, game.GetProperty("winner").GetString());
        Assert.Equal(1, state.GetProperty("winsA").GetInt32() + state.GetProperty("winsB").GetInt32());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("draft").ValueKind);

        // Tekrar izleme: aynı maç, aynı olaylar.
        var replay = await Client().GetFromJsonAsync<JsonElement>($"/api/matches/{id}");
        Assert.Equal(events.Count, replay.GetProperty("events").GetArrayLength());
        Assert.Equal(match.GetProperty("end").GetRawText(), replay.GetProperty("end").GetRawText());
        // Tek belge (DESIGN.md §8.16): canlı yayın ile diskten gelen birebir aynı.
        Assert.True(JsonElement.DeepEquals(match, replay));
    }

    // Maç karar beklerken sekmeyi yenileyen (yeni bağlantı) karar anına kadarki belgeyi alır: aynı karar, aynı olaylar.
    [Fact]
    public async Task Karar_beklerken_baglanan_ayni_belgeyi_alir()
    {
        var ticket = await CreateLobby();
        var guestTicket = await JoinLobby(ticket.Code);
        var host = await Connect(ticket.Token);
        var guest = await Connect(guestTicket.Token);
        await host.Last();
        await guest.Last();
        await host.Invoke("Ready");
        await guest.Invoke("Ready");
        var hostIsBlue = (await host.Last()).GetProperty("blueTeam").GetString() == "A";
        await guest.Last();
        var (blue, red) = hostIsBlue ? (host, guest) : (guest, host);

        await PlayDraft(blue, red);
        Assert.True((await blue.Invoke("LockLineup")).Ok);
        await Task.Delay(220);
        Assert.True((await red.Invoke("LockLineup")).Ok);
        await Task.Delay(220);
        Assert.True((await blue.Invoke("ChoosePlan", "balanced")).Ok);
        await Task.Delay(220);
        Assert.True((await red.Invoke("ChoosePlan", "balanced")).Ok);

        var (finished, progress) = await host.NextProgressOrMatch();
        // Seed sunucuda rastgele: karar anına gelmeden biten maç (nadir) bu testin konusu değil.
        if (finished)
            return;

        var again = await Connect(guestTicket.Token);
        var (_, resent) = await again.NextProgressOrMatch();
        Assert.True(JsonElement.DeepEquals(progress, resent));
    }

    [Theory]
    [InlineData("yok")]                         // biçimi bozuk
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA")]      // biçimi doğru ama böyle bir maç yok
    public async Task Olmayan_mac_404(string id)
    {
        var response = await Client().GetAsync($"/api/matches/{id}");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("match_not_found", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    // 20 adım: sıradaki taraf havuzdaki ilk kullanılmamış şampiyonu ban/pick eder. Hub limiti bağlantı başına
    // saniyede 5 mesaj: hamleler arası 220 ms.
    private async Task PlayDraft(Player blue, Player red)
    {
        var pool = _factory.Services.GetRequiredService<IChampionCatalog>().All.Select(c => c.Value).ToList();
        var used = new HashSet<string>();
        foreach (var step in DraftOrder.Steps)
        {
            var player = step.Side == Side.Blue ? blue : red;
            var champion = pool.First(used.Add);
            var result = await player.Invoke(step.Kind == DraftActionKind.Ban ? "Ban" : "Pick", champion);
            Assert.True(result.Ok, result.Error);
            await Task.Delay(220);
        }
    }

    private async Task<(Player Host, Player Guest)> TwoPlayers()
    {
        var ticket = await CreateLobby();
        var guestTicket = await JoinLobby(ticket.Code);
        var host = await Connect(ticket.Token);
        var guest = await Connect(guestTicket.Token);
        // Bağlanma herkese yayınlanır (rakip "bağlandı" görür): ev sahibi iki, misafir bir olay alır. Kuyruklar boşaltılır.
        await host.Last();
        await guest.Last();
        return (host, guest);
    }

    /// <summary>Draft başlamış lobi; mavi ve kırmızı oyuncu serinin yazı turasına göre.</summary>
    private async Task<(Player Host, Player Guest, Player Blue, Player Red)> StartedDraft()
    {
        var (host, guest) = await TwoPlayers();
        await host.Invoke("Ready");
        await guest.Invoke("Ready");

        var state = await host.Last();
        var hostIsBlue = state.GetProperty("blueTeam").GetString() == "A";
        await guest.Last();
        return hostIsBlue ? (host, guest, host, guest) : (host, guest, guest, host);
    }

    private async Task<Ticket> CreateLobby()
    {
        var response = await Client().PostAsJsonAsync("/api/lobbies", new { format = "bo3", fearless = false });
        return (await response.Content.ReadFromJsonAsync<Ticket>())!;
    }

    private async Task<Ticket> JoinLobby(string code)
    {
        var response = await Client().PostAsync($"/api/lobbies/{code}/join", null);
        return (await response.Content.ReadFromJsonAsync<Ticket>())!;
    }

    private HttpClient Client()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(GatewayOnlyMiddleware.HeaderName, Secret);
        return client;
    }

    private async ValueTask<Player> Connect(string? token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, "hubs/draft"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Headers[GatewayOnlyMiddleware.HeaderName] = Secret;
                if (token is not null)
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        _connections.Add(connection);

        var player = new Player(connection);
        await connection.StartAsync();
        return player;
    }

    private static JsonElement Seat(JsonElement state, string seat) =>
        state.GetProperty("seats").EnumerateArray().Single(s => s.GetProperty("seat").GetString() == seat);

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    private sealed record Ticket(string Code, string Seat, string Token);

    internal sealed record HubResult(bool Ok, string? Error, string? Message);

    // Maçı karar anlarıyla sonuna kadar oynar (DESIGN.md §4.10 ②): her karar anında belge iki oyuncuya gider (sonuç, plan,
    // seed yok), durumda kararın son anı ve kim seçti; seçim gizli (rakip sadece "seçti"yi görür). Mavi türün ilk
    // seçeneğini (savaş / split), Kırmızı ikincisini (takas / grup) seçer. Tek taraflı kararda (§8.64: savaş sonrası, ace;
    // belgede decider) sadece seçen takım seçer, ilk seçeneği; diğeri reddedilir. Sonunda maç belgesi (MatchReady) ve karar
    // sayısı.
    private static async Task<(JsonElement Match, int Decisions)> PlayDecisions(Player host, Player guest, Player blue, Player red)
    {
        // Tek taraflı kararda seçmeyenin cevabı (varsayılanı) testte bilinmez: null, karşılaştırmada atlanır.
        var chosen = new List<(string? Blue, string? Red)>();
        for (var decisions = 0; ; decisions++)
        {
            var (finished, document) = await host.NextProgressOrMatch();
            if (finished)
            {
                // Maç belgesinde kararlar açık: iki takımın seçimi.
                var made = document.GetProperty("events").EnumerateArray().Where(e => e.GetProperty("type").GetString() == "decision")
                    .Select(d => (d.GetProperty("blue").GetString()!, d.GetProperty("red").GetString()!)).ToList();
                Assert.Equal(chosen.Count, made.Count);
                Assert.All(chosen.Zip(made), pair =>
                {
                    if (pair.First.Blue is { } b) Assert.Equal(b, pair.Second.Item1);
                    if (pair.First.Red is { } r) Assert.Equal(r, pair.Second.Item2);
                });
                return (document, decisions);
            }

            Assert.False(document.TryGetProperty("end", out _));
            Assert.False(document.TryGetProperty("plans", out _));
            Assert.False(document.TryGetProperty("seed", out _));
            var decision = document.GetProperty("decision");
            Assert.Equal(decisions, decision.GetProperty("index").GetInt32());
            var options = Strings(decision.GetProperty("options"));
            Assert.Contains(options, (string[][])[["fight", "trade"], ["split", "group"], ["chase", "push"], ["finish", "reset"]]);
            var decider = decision.TryGetProperty("decider", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var t = decision.GetProperty("t").GetDouble();
            Assert.All(document.GetProperty("events").EnumerateArray(), e => Assert.True(e.GetProperty("t").GetDouble() < t));

            var index = decisions;
            var asked = (await host.Until(s => Decision(s) is { } d && d.GetProperty("index").GetInt32() == index))
                .GetProperty("live").GetProperty("decision");
            if (decider is not null)
            {
                // Tek taraflı: seçmeyen baştan "seçti" görünür; seçmeye kalkarsa reddedilir.
                var (chooser, waiter, side) = decider == "blue" ? (blue, red, "blue") : (red, blue, "red");
                Assert.False(asked.GetProperty($"{side}Chosen").GetBoolean());
                Assert.True(asked.GetProperty($"{(side == "blue" ? "red" : "blue")}Chosen").GetBoolean());
                await Task.Delay(220);
                Assert.Equal("not_your_decision", (await waiter.Invoke("Decide", options[0])).Error);
                await Task.Delay(220);
                Assert.True((await chooser.Invoke("Decide", options[0])).Ok);
                chosen.Add(side == "blue" ? (options[0], null) : (null, options[0]));
                continue;
            }

            Assert.False(asked.GetProperty("blueChosen").GetBoolean());

            // Geçersiz ve ikinci seçim sadece ilk kararda denenir: her kararda üç çağrı hub'ın saniyede 5 sınırına takılıyordu.
            await Task.Delay(220);
            if (decisions == 0)
                Assert.Equal("invalid_decision", (await blue.Invoke("Decide", "kac")).Error);
            Assert.True((await blue.Invoke("Decide", options[0])).Ok);
            var seen = (await guest.Until(s => Decision(s) is { } d && d.GetProperty("index").GetInt32() == index
                                             && d.GetProperty("blueChosen").GetBoolean()))
                .GetProperty("live").GetProperty("decision");
            Assert.DoesNotContain(options[0], seen.GetRawText());
            await Task.Delay(220);
            if (decisions == 0)
                Assert.Equal("decision_chosen", (await blue.Invoke("Decide", options[1])).Error);
            Assert.True((await red.Invoke("Decide", options[1])).Ok);
            chosen.Add((options[0], options[1]));
        }
    }

    // Durumdaki bekleyen karar; yoksa null.
    private static JsonElement? Decision(JsonElement state) =>
        state.GetProperty("live") is { ValueKind: JsonValueKind.Object } live
        && live.GetProperty("decision") is { ValueKind: JsonValueKind.Object } decision
            ? decision
            : null;

    /// <summary>Bir oyuncunun bağlantısı: gelen LobbyUpdated, MatchReady ve MatchProgress olaylarını sırayla biriktirir.</summary>
    private sealed class Player
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

        private readonly HubConnection _connection;
        private readonly BlockingCollection<JsonElement> _updates = [];
        private readonly BlockingCollection<JsonElement> _matches = [];
        private readonly BlockingCollection<JsonElement> _previews = [];
        private readonly BlockingCollection<JsonElement> _progress = [];
        private int _received;

        public Player(HubConnection connection)
        {
            _connection = connection;
            connection.On<JsonElement>("LobbyUpdated", state =>
            {
                Interlocked.Increment(ref _received);
                _updates.Add(state);
            });
            connection.On<JsonElement>("MatchReady", match => _matches.Add(match));
            connection.On<JsonElement>("MatchProgress", progress => _progress.Add(progress));
            connection.On<JsonElement>("OpponentPreview", preview => _previews.Add(preview));
        }

        /// <summary>Sıradaki MatchProgress ya da MatchReady (hangisi önce gelirse; en fazla 5 sn).</summary>
        public Task<(bool Finished, JsonElement Document)> NextProgressOrMatch() => Task.Run(() =>
        {
            var deadline = DateTime.UtcNow + Wait;
            while (DateTime.UtcNow < deadline)
            {
                if (_matches.TryTake(out var match))
                    return (true, match);
                if (_progress.TryTake(out var progress, 20))
                    return (false, progress);
            }

            throw new TimeoutException("MatchProgress ya da MatchReady gelmedi.");
        });

        /// <summary>Sıradaki rakip ön izlemesi (en fazla 5 sn beklenir).</summary>
        public Task<JsonElement> NextPreview() => Task.Run(() =>
            _previews.TryTake(out var preview, Wait) ? preview : throw new TimeoutException("OpponentPreview gelmedi."));

        /// <summary>Kuyrukta bekleyen (okunmamış) rakip ön izlemesi sayısı.</summary>
        public int Previews => _previews.Count;

        public Task<HubResult> Preview(string? champion) => _connection.InvokeAsync<HubResult>("Preview", champion);

        /// <summary>Sıradaki oynanan maç (en fazla 5 sn beklenir).</summary>
        public Task<JsonElement> NextMatch() => Task.Run(() =>
            _matches.TryTake(out var match, Wait) ? match : throw new TimeoutException("MatchReady gelmedi."));

        public int Received => Volatile.Read(ref _received);

        public Task Disconnect() => _connection.StopAsync();

        public Task<HubResult> Invoke(string method, string champion, Guid? actionId = null) =>
            _connection.InvokeAsync<HubResult>(method, champion, actionId ?? Guid.NewGuid());

        public Task<HubResult> Invoke(string method) =>
            _connection.InvokeAsync<HubResult>(method, Guid.NewGuid());

        /// <summary>Sıradaki olay (en fazla 5 sn beklenir).</summary>
        public Task<JsonElement> Next() => Task.Run(() =>
            _updates.TryTake(out var state, Wait) ? state : throw new TimeoutException("LobbyUpdated gelmedi."));

        /// <summary>Kısa bir süre içinde gelen olayların sonuncusu.</summary>
        /// <summary>Koşulu sağlayan ilk durum (sıradakiler okunarak, en fazla 5 sn): yayın gecikse de eski durum okunmaz.</summary>
        public async Task<JsonElement> Until(Func<JsonElement, bool> condition)
        {
            while (true)
            {
                var state = await Next();
                if (condition(state))
                    return state;
            }
        }

        public async Task<JsonElement> Last()
        {
            var state = await Next();
            await Task.Delay(100);
            while (_updates.TryTake(out var newer))
                state = newer;
            return state;
        }
    }
}
