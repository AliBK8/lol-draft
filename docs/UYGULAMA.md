# Uygulama notları (§8.10 ve sonrası)

Tasarım dokümanının parçası; harita ve ilkeler: [DESIGN.md](DESIGN.md). Bölüm numaraları (§) bütün dosyalarda ortaktır. Her adım bittiğinde buraya yeni bir §8.x eklenir: bir isteğin/olayın yolu, "Konu | Nerede | Karar ve neden" tablosu, testler.

---

### 8.10 Uygulama: 4c (gateway + API hattı)

**Bir isteğin yolu:** İstemci → Gateway: iletilmiş başlıklar (sadece güvenilen proxy) → correlation id → güvenlik başlıkları (OnStarting) → gövde sınırı → HTTPS/HSTS (production) → yönlendirme (beyaz liste) → rate limit → JWT → rota politikası → YARP (istemcinin sır başlığı silinir, gerçek sır eklenir) → API: `GatewayOnlyMiddleware` → correlation id = TraceIdentifier → uç nokta.

| Önlem | Nerede | Karar ve neden |
|---|---|---|
| Sadece gateway'den | `Api/Middleware/GatewayOnlyMiddleware.cs` | `X-Gateway-Secret` tam bir değer ve eşleşmeli; ikisi de SHA-256'dan geçip `FixedTimeEquals` (zamanlama saldırısı, uzunluk sızıntısı yok). Red **404** (403 "burada bir şey var" der). |
| Sır taklidi | `Gateway/Proxy/GatewayTransforms.cs` | İstemcinin gönderdiği sır başlığı silinir, yerine gerçeği yazılır. |
| Beyaz liste | `Gateway/appsettings.json` `ReverseProxy:Routes` | Sadece listedeki yol + metot iletilir; API'ye eklenen uç nokta otomatik dışarı açılmaz. Bilinmeyen yol 404, yanlış metot 405, ikisi de API'ye ulaşmaz. |
| Rate limit | `Gateway/RateLimiting/GatewayRateLimiting.cs` | §8.5 tablosu (global token bucket + rota politikaları), IP'ye göre. **Kimlik doğrulamadan önce**: sel saldırısı imza doğrulamasına CPU harcatmaz. 429 + `Retry-After`. `simulate-heavy` ağır uçlar gelince. |
| JWT | `Gateway/Auth/GuestAuthentication.cs` | HS256 dışı algoritma reddedilir (`alg: none`), yayıncı `lol-draft`, hedef `lol-draft-game`, saat toleransı 30 sn (varsayılan 5 dk), `MapInboundClaims = false`. Hub yolunda token `access_token` sorgusundan, diğer yollarda sadece `Authorization` başlığından. `guest` politikası: imza + `lobby` + `seat` claim'i; yoksa 403. |
| Token loglanmaz | `appsettings.json` | `Microsoft.AspNetCore.Hosting.Diagnostics` ve `Yarp` Warning: Information seviyesi istek URL'sini (sorgudaki `access_token` dahil) yazardı. |
| İstemci IP'si | `Gateway/Program.cs` ForwardedHeaders | Varsayılan "localhost'a güven" de silinir; sadece `Gateway:TrustedProxies` listesi. Yoksa herkes `X-Forwarded-For`'a sahte IP yazıp rate limit'i atlatırdı. **Düzeltme (2026-11-11):** liste boşken iletilmiş başlıklar hiç işlenmez (`ForwardedHeaders.None`). İlk hâlde açık vardı: `KnownProxies` ve `KnownIPNetworks` ikisi de boşsa ASP.NET Core adres kontrolünü kapatıp herkese güvenir. TestServer'da uzak adres null olduğu için testler görmüyordu; test hattına gerçekçi istemci adresi verilince yakalandı (`LobbyFlowTests`, §8.14). |
| Başlıklar | `Gateway/Middleware/SecurityHeadersMiddleware.cs` | CSP (kendi origin + Google Fonts, `frame-ancestors 'none'`, `object-src 'none'`), nosniff, Referrer-Policy, X-Frame-Options, Permissions-Policy; `Server` silinir. OnStarting'de: proxy'lenen cevaba da girer, API ezemez. |
| Gövde sınırı | `Gateway/Middleware/RequestSizeLimitMiddleware.cs` + Kestrel | 16 KB; Content-Length büyükse gövde okunmadan 413, chunked'da Kestrel sınırı. |
| Correlation id | `Gateway/Middleware/CorrelationIdMiddleware.cs` | Gelen değer sadece `[A-Za-z0-9-]{1,64}` ise korunur (log enjeksiyonu), yoksa yeni GUID; API'ye iletilir, cevaba yazılır. |
| Sırlar | `GatewaySettings.cs`, `ApiSettings.cs` | `GATEWAY_SECRET` (≥ 32 karakter), `JWT_SIGNING_KEY` (≥ 32 bayt); eksik/zayıfsa uygulama açılmaz. |

**Uç noktalar (şu an):** sadece `GET /api/health` (API'de gerçek). Lobi, maç ve hub rotaları gateway'de tanımlı (politikalarıyla) ama API'de henüz uç noktaları yok (404); sıradaki adımda gelecekler.

**Testler:** `LolDraft.Api.Tests/GatewayOnlyTests` (8) ve yeni `LolDraft.Gateway.Tests` (21). Gateway testleri iki uygulamayı bellekte bağlar: YARP'ın HTTP istemcisi (`IForwarderHttpClientFactory`) API test sunucusunun handler'ına yönlendirilir; API'nin önündeki gözcü (`IStartupFilter`) API'ye hangi isteğin hangi sır başlığıyla ulaştığını kaydeder ("API'ye hiç ulaşmadı" kanıtlanabilir). Ayrıca gerçek süreçlerle (Kestrel + gerçek HTTP) duman testi yapıldı: sağlık 200 + başlıklar, API'ye doğrudan 404, tokensiz 401, beyaz liste dışı 404, 6. lobi 429, 20 KB 413.

**Geliştirmede çalıştırma:**
```
dotnet user-secrets set GATEWAY_SECRET "<en az 32 rastgele karakter>" --project src/LolDraft.Api
dotnet user-secrets set GATEWAY_SECRET "<aynı değer>"                  --project src/LolDraft.Gateway
dotnet user-secrets set JWT_SIGNING_KEY "<en az 32 rastgele karakter>" --project src/LolDraft.Gateway
dotnet user-secrets set JWT_SIGNING_KEY "<aynı değer>"                 --project src/LolDraft.Api
dotnet run --project src/LolDraft.Api       # http://localhost:5100 (iç)
dotnet run --project src/LolDraft.Gateway   # https://localhost:5001, http://localhost:5000 (dış)
```
Rastgele değer: `openssl rand -base64 48`. JWT anahtarı iki uygulamada aynı: API imzalar, gateway doğrular.

### 8.11 Uygulama: 4e-1 (lobi + misafir token)

**Lobi açmanın yolu:** `POST /api/lobbies {format, fearless}` → gateway (`lobby-create` limiti) → `LobbyEndpoints.Create` (format metni → `SeriesFormat`) → `CreateLobby`: CSPRNG'den kod (16 bayt), oyuncu kimliği (16 bayt) ve yazı tura (ilk mavi) → `Lobby.Create` (seri ayarı havuza sığıyor mu) → depoya ekle → token üret → `{code, seat: "A", token}`.

**Katılmanın yolu:** `POST /api/lobbies/{code}/join` → `JoinLobby`: yeni oyuncu kimliği → `ILobbyRepository.Execute(code, lobby => lobby.Join(player))` (lobinin kilidi altında) → koltuk alındıysa token → `{code, seat: "B", token}`.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Lobi kuralları | `Domain/Lobby.cs` | Açan A'ya, katılan B'ye oturur; boş koltuk bir kez alınır (`lobby_full`). Lobi serinin sahibi; seri ayarı lobi açılırken doğrulanır (rakip davet edildikten sonra değil). |
| Kod ve kimlik | `Domain/LobbyCode.cs`, `PlayerId.cs` | 128 bit, base64url, 22 karakter. Rastgele baytlar dışarıdan gelir (Domain saf); istemciden gelen değer katı biçimden geçer. |
| Aktif lobiler bellekte | `Infrastructure/Lobbies/InMemoryLobbyRepository.cs` | Canlı draft her hamlede değişir, diske yazmak gereksiz. Bedeli: yeniden başlatmada açık lobiler düşer, tek API kopyası. Port async ve kilit portun içinde: kalıcı depoya geçiş sadece bu sınıfı değiştirir. |
| Eşzamanlılık | aynı | `Execute` işlemi lobi başına `lock` altında koşturur; `Lobby` eşzamanlılık bilmez. Aynı anda 10 katılmadan biri oturur (test). Canlı `Lobby` dışarı verilmez, okuma da kilit altında kopya (`LobbyView`) üretir. |
| Token | `Infrastructure/Auth/GuestTokenService.cs` | Üretir ve doğrular. Doğrulama gateway'le aynı kurallar (sadece HS256, yayıncı, hedef, süre, 30 sn tolerans). Claim'ler değer nesnelerinden geçer; `seat` sadece tam "A"/"B". |
| API de doğrular | `Api/Lobbies/LobbyEndpoints.cs` | Gateway imzayı doğrulayıp geçirir; API claim'leri imzasız okumaz, kendisi de doğrular. Sonra yetki: token'daki lobi = yoldaki lobi ve oyuncu o koltukta oturuyor mu (`not_in_lobby`, 403). |
| Hata → HTTP | aynı | `unauthorized` 401, `not_in_lobby` 403, `lobby_not_found` 404 (biçimi bozuk kod da), `lobby_full` 409, diğerleri (`pool_too_small`, `invalid_format`) 400. Gövde: `{error, message}`. |
| Şampiyon listesi | `Infrastructure/Champions/EmbeddedChampionCatalog.cs` | `data/champions.json` derlemeye gömülür (tek kaynak); şimdilik sadece kimlikler. Okuyucu `Infrastructure/Champions/ChampionFile.cs` (denge aracıyla ortak, 2026-11-11): bilinmeyen sınıf/rol, aralık dışı değer, geçersiz ya da tekrar eden kimlikte uygulama açılmaz. |
| Kayıt | `Infrastructure/InfrastructureServices.cs` | `AddInfrastructure(jwtSigningKey)` tek public kapı; gerçekler `internal sealed`. API açılışta `JWT_SIGNING_KEY` ister (≥ 32 bayt), yoksa açılmaz. |

### 8.12 Uygulama: 4e-2a (canlı draft hub'ı)

**Bir hamlenin yolu:** istemci `Pick("zed", actionId)` → (gateway: JWT, `hub-connect`) → API `GuestAuthenticationHandler` (token Bearer başlığından, hub yolunda başlık yoksa `access_token` sorgusundan) → `DraftHub.Pick` (metin → `ChampionId`, `Guid` → `ActionId`) → `LobbyCommands.Pick` → `ILobbyRepository.Execute` (lobi kilidi) → token'daki koltuk = lobideki koltuk mu → `Lobby.Pick(player, actionId, …)`: tekrar kontrolü, koltuk → bu maçtaki renk (`Series.SideOf`) → `DraftSession.Pick` → başarılıysa yeni durum (`LobbyView`) aynı kilidin altında üretilir → hamleyi yapana `{ok, error, message}`, gruptaki herkese `LobbyUpdated`.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Draft başlangıcı | `Domain/Lobby.Ready` | İki koltuk da hazır deyince `Series.StartDraft`; hazırlar sıfırlanır, serinin sonraki maçında yeniden "hazır" denir (karar 2026-11-10). Lobi dolmadan `lobby_not_full`, maç sürerken `game_in_progress`. |
| Yetki ve renk | `Domain/Lobby` | Hamle oyuncu kimliğiyle gelir; lobide değilse `not_in_lobby`. Token renk taşımaz: koltuk her maç seriden renge çevrilir. |
| Tekrar koruması | `Domain/Lobby.Once`, `ActionId` | Aynı oyuncu + aynı `actionId` → ilk sonuç (başarılı ya da hatalı) aynen döner, hamle tekrarlanmaz. Lobi başına son 64 kimlik. Lobide olmayanın kimliği saklanmaz. Boş Guid `invalid_action_id`. |
| Kimlik doğrulama | `Api/Auth/GuestAuthenticationHandler.cs` | Doğrulamanın tek gerçeği `IGuestTokenService`; handler sadece token'ı bulur. REST GET de aynı handler'ı kullanır (`RequireAuthorization`). Hub `[Authorize]`: token yoksa negotiate 401. Token geçerli ama oyuncu lobide değilse `OnConnectedAsync` bağlantıyı kapatır. |
| Yayın | `Api/Hubs/DraftHub.cs` | Her lobi bir SignalR grubu (`lobby:{kod}`). Bağlanan önce güncel durumu alır. Başarısız hamle yayınlanmaz, sadece yapana hata döner. |
| Yayın sırası (`revision`) | `Domain/Lobby.Revision`, `LobbyStateDto.revision` | Görüntü kilit altında üretilir ama yayın kilidin dışında gider: aynı anda iki istek gelirse (iki `Ready`, hamle + saat tiki) yayınlar ağda yer değiştirebilir ve istemci eski durumda kalırdı (ör. draft başladı ama ekranda "hazır bekleniyor", oyuncu sırasını kaçırır). Lobi her görünür değişimde (oturma, bağlanma, kopma, başarılı yeni hamle, saatin değiştirdiği tik) sürümü bir artırır; başarısız ya da tekrar gelen hamle artırmaz. **İstemci kuralı:** elindekinden küçük ya da eşit `revision`'lı `LobbyUpdated`'ı yok sayar (2026-11-11). |
| Geri sayım | `LobbyStateDto.serverNow` + `draft.deadline` | Saniyelik mesaj yok: kalan = deadline − serverNow, istemci kendi saatiyle çizer (saat farkını serverNow'dan düzeltir). Süre dolunca karar sunucunun (4e-2b sayaç servisi). |
| JSON sözleşmesi | `Api/Lobbies/LobbyDtos.cs` | Domain tipleri doğrudan serileştirilmez; adlar elle çevrilir: faz `ban1…completed`, taraf `blue/red`, adım `ban/pick`, koltuk `A/B`, yuvalar `top, jungle, mid, bot, support`. |
| SignalR sınırları | `Api/Program.cs` | Mesaj ≤ 4 KB, canlılık 15 sn, istemci zaman aşımı 30 sn (§8.6). |

Testler: Domain (hazır, renk çevirisi, tekrar), Api (gerçek SignalR istemcisi, long polling: bağlanma, yayın, sıra dışı hamle, tekrar, geçersiz şampiyon, token'sız/bozuk token), Gateway (hub YARP üzerinden uçtan uca; token'sız hub isteği API'ye ulaşmaz).

### 8.13 Uygulama: 4e-2b (lobi saati + hub mesaj limiti)

**Lobi saati:** tek arka plan döngüsü, zamana bağlı her şey buradan (sayaç; 4e-2c'de hükmen galibiyet ve temizlik de). `LobbyClockService` (`PeriodicTimer`, 250 ms) → `AdvanceLobbies` → her lobi kendi kilidi altında `Lobby.Advance(now, random)` → durumu değişenler gruba `LobbyUpdated`.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Karar Domain'de | `Domain/Lobby.Advance` | Adımın süresi dolduysa `DraftSession.Timeout` (boş ban / rastgele uygun pick / swap biter). Servis sadece zamanlar ve yayınlar. |
| Hamleyle yarış | aynı | İkisi de lobi kilidinden geçer. Süre dolduktan sonra gelen hamle `turn_expired` (ya da sıra çoktan geçmiş), süre dolmadan zaman aşımı olmaz: aynı adım iki kez oynanamaz. |
| Gecikme | `Api/Background/LobbyClockService.cs` | Süre dolduktan en geç ~250 ms sonra uygulanır. Tikteki hata loglanır, döngü durmaz (durursa hiçbir draft'ın süresi dolmaz). |
| Rastgele pick | `Infrastructure/InfrastructureServices.cs` | `IDraftRandom` = `RandomNumberGenerator.GetInt32`: tahmin edilemez (yoksa "süreyi bitirirsem X gelir" diye oynanırdı). |
| Ölçek | `Application/Lobbies/AdvanceLobbies.cs` | Her tikte bütün lobiler gezilir (`ILobbyRepository.Codes()`); yüzlerce lobi milisaniyeler. Binlerce olursa bitiş anına göre sıralı kuyruk. |
| Test | `LobbyClockTests` | `IClock` elle ilerletilir ("31 sn geçti"), döngü gerçek. Test saati gerçek "şimdi"den başlar: token o saatle imzalanır, doğrulama sistem saatine bakar. |

**Hub mesaj limiti** (`Api/Hubs/RateLimitHubFilter.cs`, `IHubFilter`): bağlantı başına saniyede 5, dakikada 60. Aşan mesaj hub metoduna hiç ulaşmaz, yapana `rate_limited` döner. Her ret bir ihtar; dakikada 10 ihtar → bağlantı kapatılır (karar 2026-11-10).
- Sayaç `SlidingWindow` (kayan pencere, olay zamanları kuyrukta): .NET'in hazır sınırlayıcıları otomatik yenileme için bağlantı başına zamanlayıcı açar, bu açmaz. Zaman `TimeProvider`'dan: test elle ilerletir.
- Sayaçlar bağlantının `Items`'ında yaşar, bağlantıyla birlikte gider. Kilit yok: SignalR bir bağlantının çağrılarını sırayla işler.
- Önce saniye, sonra dakika: saniyeye takılan mesaj dakika bütçesini harcamaz; reddedilen deneme pencereye yazılmaz (ısrar pencereyi uzatmaz).

### 8.14 Uygulama: 4e-2c (bağlantı takibi, hükmen galibiyet, kapanış, IP sınırı)

**Lobi saatinin kararları** (`Lobby.Advance`, sırayla; ilk tutan uygulanır):
1. **Kapanış:** kimse bağlı değilse son çıkıştan 5 dk sonra (karar 2026-11-11), ya da 30 dk hiç hareket yoksa (bağlı oyuncu olsa da, §8.6). Lobi depodan kilidin içinde silinir, bağlı kalan `LobbyClosed` alır. Lobi açılıp hiç bağlanılmazsa da 5 dk kuralı işler: oturan ama bağlanmamış koltuk "yok" sayılır.
2. **Hükmen galibiyet:** seri başladıktan sonra (ilk draft başladı) bir koltuk 2 dk kesintisiz yoksa ve rakibi bağlıysa `Series.Forfeit`: rakip seriyi alır, yarım draft atılır, `endReason: "forfeit"`. İkisi birden yoksa kimse kazanmaz, lobi 1. maddeyle kapanır.
3. **Zaman aşımı:** draft adımının süresi dolduysa (§8.13).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Bağlantı sayımı | `Domain/Lobby.Connect/Disconnect` | Koltuk başına açık bağlantı sayısı: iki sekmeden biri kapanınca oyuncu "yok" sayılmaz. Sayı sıfıra düştüğü an `AbsentSince`. |
| Hub olayları | `Api/Hubs/DraftHub.cs` | `OnConnectedAsync` → `Connect` (lobide değilse bağlantı kapanır), `OnDisconnectedAsync` → `Disconnect`; ikisi de yeni durumu herkese yayınlar (rakip "bağlandı/ayrıldı" görür). Sadece sayılan bağlantı düşülür. |
| Gecikme | — | SignalR kopmayı sekme kapanınca hemen, ağ gidince en geç 30 sn'de fark eder (`ClientTimeoutInterval`): hükmen pratikte 2-2,5 dk. |
| Durumda | `LobbyStateDto.seats`, `endReason` | Koltuk başına `connected` ve `absentSince`: arayüz hükmen sayacını gösterir (absentSince + 2 dk − serverNow). |
| Hareket | `Lobby.LastActivity` | Her hamle (hatalı da), katılma, bağlanma, kopma. Zaman aşımı hareket sayılmaz. |
| Silme yarışı | `InMemoryLobbyRepository.Execute` | Kilidi beklerken lobi silinmişse işlem yapılmaz (`lobby_not_found`): kapanmış lobide hamle oynanmaz. |
| IP başına 3 lobi | `CreateLobby`, `ILobbyRepository.TryAdd` | Sayma ve ekleme tek kilit altında: aynı anda gelen 10 istekten tam 3'ü açar (test). Aşınca 429 `too_many_lobbies`. IP Domain'e girmez (kötüye kullanım kuralı, depo + Application). Lobi kapanınca sayaç düşer. |
| İstemci IP'si | `Gateway/Proxy/GatewayTransforms.cs`, API `X-Client-Ip` | Gateway istemcinin yazdığı `X-Client-Ip`'yi siler, kendi gördüğü adresi yazar (sır başlığıyla aynı desen). `X-Forwarded-For`'a güvenilmez. YARP istemci başlıklarını dönüşümlerden sonra tembel kopyalar: `ProxyRequest.Headers`'a doğrudan yazmak istemcinin değerini silmez; `RequestTransform.RemoveHeader/AddHeader` kullanılır. |

Bu adımda bulunan açık: gateway'in güvenilen proxy listesi boşken herkesin `X-Forwarded-For`'una güveniyordu (§8.10 "İstemci IP'si" satırı, düzeltildi; regresyon testi `Sahte_forwarded_for_ile_gateway_rate_limiti_atlatilamaz`).

Kalan: rejoin (ertelendi). Draft bitince simülasyon + `RecordGame` 4f'de.

### 8.15 Uygulama: 4f-1 (simülasyon bağlantısı)

**Bir maçın yolu:** ikinci `LockLineup` (ya da swap süresinin dolması, lobi saati) draft'ı bitirir → aynı lobi kilidinin içinde `PlayMatch.PlayIfDrafted`: swap sonrası dizilim → katalogdan profiller (`TeamDraft`, yuva sırası) → seed (CSPRNG) → `IMatchSimulator` → `Lobby.RecordGame(kazanan renk, MatchId)` → kilit bırakılır → `IMatchRepository.Save` → gruba önce `MatchReady` (maç), sonra `LobbyUpdated` (skor, `games`).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kilit altında simülasyon | `Application/Matches/PlayMatch.cs` | "Draft bitti" ile "sonuç yazıldı" arasına hamle ya da tik giremez. Simülasyon ~1 ms, kilidi uzatmaz. Hamle yolu (`LobbyCommands`) ve saat yolu (`AdvanceLobbies`) aynı servisi çağırır. |
| Yazma ve yayın sırası | `LobbyCommands`, `AdvanceLobbies`, `DraftHub.Publish`, `LobbyClockService` | Kayıt kilidin dışında (depo async) ama yayından önce: link yayınlandığında maç okunabilir. Önce `MatchReady`, sonra skoru taşıyan `LobbyUpdated`. |
| Skorun açıklanması | istemci | Sunucu sonucu hemen yazar ve yayınlar; istemci maçı oynatırken skoru, `games`'teki son kazananı ve seri sonucunu oynatma bitene (ya da "sona atla"ya) kadar göstermez (karar 2026-11-12). Sonucu erken görmek avantaj sağlamaz (maç oynanmış). |
| Maç kimliği | `Domain/MatchId` | 128 bit rastgele (lobi kodu gibi): tekrar izleme linki token istemez, tahmin edilemezliği gizliliğidir. `SeriesGame.Match` ile seride saklanır. |
| Seed | `PlayMatch` | `ISecureRandom`'dan 32 bit; istemciye hiç gitmez (§8.6). Kayıtta teşhis için durur, replay onu kullanmaz. |
| Motor sürümü | `MatchRecord.EngineVersion` | Motor derlemesinin MVID'si: deterministik derlemede kod değişmeden değişmez. Teşhis içindir (hangi denge ayarıyla oynandı). |
| Kayıt | `IMatchRepository` → `Infrastructure/Matches/InMemoryMatchRepository` | 4f-1: bellekte, en fazla 2.000 maç (en eskisi atılır; maç ~50 KB). Sunucu yeniden başlarsa replay'ler düşer. 4f-2'de SQLite (port aynı). |
| JSON sözleşmesi | `Api/Matches/MatchDtos.cs` | Motor tipleri doğrudan serileştirilmez; olaylar §4.9 adlarıyla (`kill`, `tower`, …, `split`, `dragonSoul`) elle çevrilir. Bilinmeyen olay tipi hata fırlatır (sessizce kaybolmasın). Seed ve `ScoreBreakdown` dışarı çıkmaz. `blueTeam` koltuğu verir: istemci rengi koltuğa çevirir. |
| Tekrar izleme ucu | `Api/Matches/MatchEndpoints.cs` | `GET /api/matches/{id}`: token yok, gateway'de `replay` limiti (IP başına dk'da 60). Bozuk ya da olmayan kimlik ikisi de 404 `match_not_found`. |
| Hata → HTTP | `Api/ApiErrors.cs` | Bütün uç noktaların ortak tablosu (lobi + maç). |

Testler: Domain (`Lobby.RecordGame`: skor, renk değişimi, sürüm, draft bitmeden reddedilir), Api (gerçek SignalR: iki oyuncu 20 adımı oynar ve kilitler → ikisine de aynı `MatchReady`, `games`'te kimlik ve doğru koltuk, seed yok, `GET` aynı maçı döner; saat yolu: kimse oynamazsa 21 zaman aşımı sonra maçı saat oynatır, bo1 seri biter; olmayan maç 404), Gateway (replay rotası token'sız API'ye ulaşır).

### 8.16 Uygulama: 4f-2 (kalıcı replay, EF Core + SQLite)

**Bir maçın yolu (değişen kısım):** `PlayMatch` simülasyondan hemen sonra, seriye yazmadan önce maçı **bir kez** sözleşme JSON'una çevirir ve dondurur (`Replay`: sürüm + UTF-8 baytlar) → kilidin dışında `IMatchRepository.Save` → satır Brotli ile sıkıştırılıp `Matches` tablosuna → `MatchReady` aynı baytları yayınlar → `GET /api/matches/{id}` aynı baytları diskten olduğu gibi döner. Canlı yayın, kayıt ve tekrar izleme tek belgedir.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Ne saklanır | `Application/Matches/MatchReplay.cs` (`Replay`, `MatchReplay`) | İstemcinin aldığı JSON, motorun `MatchResult`'ı değil (karar 2026-11-12). Motor tipleri denge ayarıyla değişir; dondurulmuş belge eski maçı değiştirmez, okurken yeniden çeviri gerekmez. Belgenin ilk alanı `version` (şu an 1; DB'de `ReplayVersion` sütunu da aynı): sözleşme kırılırsa artar, istemci eski sürümü buna bakıp tanır. |
| Çeviri nerede | `Application/Matches/MatchReplay.cs` (eski `Api/Matches/MatchDtos.cs`) | Kaydı yazan Application olduğu için çeviri Api'den taşındı. Biçim değişmedi: `JsonSerializerDefaults.Web` (4f-1'deki `Results.Ok` ile aynı camelCase). Belge `RecordGame`'den önce üretilir: çeviri hata verirse (sözleşmede olmayan olay) skor da yazılmaz. |
| Yayın | `Api/Matches/ReplayPayload.cs`, `DraftHub.Publish`, `LobbyClockService` | `MatchReady` gövdesi belgeden okunan `JsonElement`; SignalR olduğu gibi yazar. Test: canlı belge ile GET'ten gelen `JsonElement.DeepEquals`. |
| Tablo | `Infrastructure/Matches/MatchRow.cs`, `MatchDbContext.cs` | `Matches`: `Id` (anahtar), `Lobby`, `GameNumber`, `BlueTeam`, `Seed`, `EngineVersion`, `PlayedAt` (Unix ms, indeksli: SQLite tarih tipi bilmez), `ReplayVersion`, `Replay` (Brotli BLOB). Ölçüm (20 maç): belge ~32 KB, sıkıştırılmış ~5,3 KB (6 kat). Bozuk satır programcı hatası: okurken fırlatır. |
| Depo | `Infrastructure/Matches/SqliteMatchRepository.cs` | Singleton depo, her işlem kendi `DbContext`'iyle (`IDbContextFactory`; DbContext iş parçacığı güvenli değil). Sorgular EF ile parametreli; silme tek `DELETE … WHERE PlayedAt < @p` (`ExecuteDeleteAsync`). |
| Kayıt hatası | `IMatchRepository.Save` sözleşmesi | **Fırlatmaz, loglar.** 4f-1'de bellekte hata olmuyordu; diskte olabilir. Fırlatsaydı saat tikinde diğer lobilerin tiki ve yayınları yarıda kalır, hamlede `MatchReady` gitmezdi (skor zaten yazılmışken). Yazılamayan maçın sadece linki 404 verir. Logda maç kimliği yok (linkin kendisi, §8.6). |
| İptal | `LobbyCommands`, `AdvanceLobbies` | `Save` `CancellationToken.None` ile: hamlenin token'ı hamleyi yapanın bağlantısıdır; o tam bu anda koparsa oynanmış maç kaydedilmeden kalırdı. |
| Migration | `Infrastructure/Matches/Migrations`, `InfrastructureServices.InitializeAsync` | API açılırken `MigrateAsync` (istek kabul etmeden önce); şema uyuşmazsa uygulama açılmaz. Dosyada `PRAGMA journal_mode=WAL` (okuma yazmayı beklemez; sabit PRAGMA, girdisiz). Yeni migration: `dotnet ef migrations add <Ad> --project src/LolDraft.Infrastructure --startup-project src/LolDraft.Infrastructure --output-dir Matches/Migrations --namespace LolDraft.Infrastructure.Matches.Migrations` (araç repoda: `dotnet-tools.json`, dotnet-ef 10.0.14; tasarım zamanı fabrikası `MatchDbContextDesignFactory`). |
| Yer | `ApiSettings` `MATCH_DB_PATH`, `Infrastructure/Matches/MatchStorage.cs` | Dosya yolu; klasör yoksa açılır. Üretimde zorunlu (unutulursa replay'ler sessizce kaybolmasın). Geliştirme/test ortamında verilmezse bellekte (her uygulama örneğine ayrı adlı paylaşılan bellek veritabanı; açık tutan "çapa" bağlantı). `launchSettings`: `data/local/matches.db` (`*.db` gitignore'da). Docker: `/data/matches.db` volume'da (6. adım). |
| Saklama süresi | `Application/Matches/PruneMatches.cs`, `Api/Background/MatchRetentionService.cs`, `MATCH_RETENTION_DAYS` | Varsayılan 180 gün, 0 = hiç silme (karar 2026-11-12). Açılışta bir, sonra günde bir. Silinen maçın linki 404. Geçersiz değer (negatif, sayı değil) uygulamayı açmaz. |
| Lobi ve seri | — | Değişmedi: aktif lobiler bellekte (§8.11). Seri sonucu `games` içinde maç kimliğiyle lobi yaşadıkça durur; lobi kapanınca sadece replay'ler kalır. |

Testler (`MatchStorageTests`, her test kendi geçici dosyasıyla): yeniden başlatmadan sonra aynen okunur (seed üst sınırı dahil) · belge sıkıştırılmış yazılır · aynı kimlik ikinci kez fırlatmaz · 180 günden eskiler silinir, yenisi kalır · 0 gün hiç silmez · API yeniden başlasa da GET kayıtlı baytları döner · üretimde yol zorunlu, geliştirmede bellek · saklama ayarı geçerli/geçersiz değerler. `DraftHubTests`: canlı `MatchReady` ile GET birebir aynı (`DeepEquals`).

Kalan: rejoin (ertelendi). Yedekleme (SQLite `.backup` cron'u) Docker adımında (§8.8).

### 8.17 Uygulama: 5a (ön yüz iskeleti, şampiyon listesi, gateway'de istemci)

**Bir sayfanın yolu:** tarayıcı `/l/{kod}` ister → gateway: yönlendirme hiçbir YARP rotası bulmaz, yol bir istemci yolu → `index.html` (no-cache) → React Router `/l/:code` → `sessionStorage`'da bu lobinin token'ı varsa `GET /api/lobbies/{kod}`, yoksa "Katıl" (`POST /join`). Geliştirmede sayfayı Vite (5173) sunar, `/api` ve `/hubs` gateway'e (5000) proxy'lenir.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Şampiyon listesi | `Application/Matches/ListChampions.cs`, `Api/Champions/ChampionEndpoints.cs` | `GET /api/champions`: `id`, `name`, `roles`, `offRole` (yuva → ceza). `champions.json` istemciye gömülmez: içinde gizli motor sayıları var (§0). Liste bir kez hesaplanır, `Cache-Control: public, max-age=300`; gateway'de token ve özel limit yok (genel IP limiti). |
| Rol dışı ceza | `Engine/MatchEngine.OffRolePenalty` | Tablo motorda tek kaynak (`OffRole`, internal); istemciye hesaplanmış değer gider, kopya tablo yok. Yeni public tip eklenmedi (mimari listesi aynı). |
| İstemci dosyaları | `Gateway/WebClient.cs` | `wwwroot`'tan statik dosya; yönlendirmeden ve rate limiter'dan **sonra** (her dosya isteği genel IP limitinden geçer), JWT'den önce. Önbellek: `index.html` no-cache, `/assets/*` (içerik hash'li) bir yıl `immutable`, diğerleri (portreler) bir gün. |
| SPA yönlendirmesi | `WebClient.IsClientRoute` | Rota eşleşmediyse ve yol GET/HEAD, uzantısız, `/api` ve `/hubs` dışı ise `index.html`. Catch-all fallback **rotası** denendi, reddedildi: aday rota olarak 405'i bozuyordu (`GET /api/lobbies` 404 oluyordu). Beyaz liste korunur: listede olmayan `/api/...` 404 kalır, HTML dönmez; olmayan `app.js` da 404 (HTML'i script diye yüklemez). |
| Şampiyon portreleri | `web/scripts/fetch-champion-icons.mjs` → `web/public/champions/{id}.png` (§8.67'den beri `.webp`) | Data Dragon'dan bir kez (`npm run icons`), repoda (40 × ~30 KB). Kimlik ↔ Riot anahtarı ada göre eşlenir; eşleşmeyen varsa betik durur. Kaynak sürüm `SOURCE.txt`'de (şu an 16.22.1). Sayfa altında Riot'un fan projesi notu (`Layout.tsx`). Karar §1. |
| İstemci yığını | `web/` | Vite 8 + React 19 + TypeScript 7, `react-router-dom`, `@microsoft/signalr` (5b). Stil düz CSS (`index.css`); Tailwind sonradan eklenebilir, mevcut stili bozmaz. Build satır içi script üretmez: CSP `script-src 'self'` değişmedi. |
| Token | `web/src/session.ts` | Lobi koduna göre `sessionStorage`: yenilenen sekme aynı koltuğa döner, sekme kapanınca silinir (localStorage'da iki sekme aynı koltuğu açardı). 401/404'te silinir. Rejoin sonradan geldi (§8.24). |
| Hata gösterimi | `web/src/api/http.ts` | Gövde `{error, message}` ise sunucunun Türkçe mesajı; gövdesizse (gateway 429) duruma göre Türkçe metin. |
| Geliştirme | `web/vite.config.ts`, `src/LolDraft.Api/appsettings.json` | Proxy gateway'e (API sır başlığı olmadan istek kabul etmez). EF'in SQL komut logları `Warning`'e çekildi (her tikte gürültü yapıyordu). |
| Windows tuzağı | `web/scripts/vitest.mjs` | Terminal küçük harfli sürücüyle (`c:\`, VS Code varsayılanı) açılınca Vitest kendi modülünü `c:/`, testleri `C:/` yolundan yükler; testler "reading 'config'" ile düşer. `npm test` Vitest'i büyük harfli dizinle başlatır. |

Çalıştırma (geliştirme): API (`dotnet run --project src/LolDraft.Api`), gateway (`dotnet run --project src/LolDraft.Gateway`), ikisine de `GATEWAY_SECRET` ve `JWT_SIGNING_KEY` (aynı değerler; user-secrets ya da ortam değişkeni); `cd web && npm run dev` → http://localhost:5173. Gateway'in build'i sunduğunu denemek için: `npm run build`, gateway'e `--webroot <tam yol>/web/dist`.

Testler: Api (`ChampionEndpointsTests`: 40 şampiyon, beş yuva, kendi rolünde 0, tablo değerleri, gizli alan yok), Gateway (`WebClientTests`: istemci yolları index.html + no-cache + CSP, hash'li dosya immutable, portre bir gün, olmayan dosya 404, `/api`/`/API`/`/hubs` SPA'ya düşmez ve API'ye ulaşmaz, `/api/champions` tokensiz), web (Vitest: hata çözme, oturum saklama). Elle: gateway + API + Vite ile lobi aç → katıl → ikinci katılım `lobby_full` → token'la durum; portreler ve CSP başlığı.

Kalan (5b): hub istemcisi, canlı lobi, draft ve swap ekranı. Arayüz henüz tarayıcıda gözle denenmedi (curl ile denendi).

### 8.18 Uygulama: 5b (canlı lobi, draft, swap, geliştirme rakibi)

**Bir hamlenin yolu (istemci):** havuzdan şampiyon seç → "Banla/Seç" → `act('Ban', id)` yeni bir `actionId` (UUID) ile `invoke` → sunucu kuralı uygular → hamleyi yapana `{ok, error, message}`, herkese `LobbyUpdated` (tam durum) → `revision` elimdekinden büyükse ekran o durumu çizer. İstemci kural hesaplamaz; havuzda soluk görünenler (ban'lı, seçilmiş, fearless) sadece görüntü, son söz sunucunun.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Bağlantı | `web/src/live/useLobbyConnection.ts` | Sekme başına tek hub bağlantısı; token `accessTokenFactory` → sorgu parametresi (WebSocket başlık gönderemez, §8.4). Bağlanınca sunucu güncel durumu kendiliğinden yollar (`OnConnectedAsync`); 5a'daki GET ve "Yenile" kalktı. |
| Yeniden bağlanma | aynı dosya, `retryPolicy` | İlk 2 dk (hükmen süresi) sık (0, 1, 2, sonra 3 sn), sonra 10 sn'de bir, 10 dk sonra vazgeç. Varsayılan politika ~30 sn'de bırakıyordu: kısa bir kopma seriyi hükmen kaybettirebilirdi. |
| Hamle tekrarı | `act` | Bağlantı tam hamle anında koparsa yeniden bağlanınca **aynı** `actionId` ile bir kez daha (sunucu ikinci kez uygulamaz, §8.12). Bağlantı ayaktayken gelen hata tekrarlanmaz. Rate limit (sn'de 5) hata fırlatmaz, başarısız cevap döner; mesajı gösterilir. |
| Eski durum | `live/revision.ts` | Küçük ya da eşit `revision` atılır (yeniden bağlanınca eski durum gelebilir). |
| Geri sayım | `live/clock.ts`, `components/Countdown.tsx` | Kalan = `deadline − (yerel saat + offset)`, offset her durumda `serverNow − yerel saat`. Yerel saat kaymış olsa da sunucuya göre sayar. Saniyede 4 çizim; sunucudan saniyelik mesaj yok. Ağ gecikmesi ihmal (saniye çözünürlüğü). |
| Draft ekranı | `screens/DraftBoard.tsx`, `live/draft.ts` | Faz, sıra, sayaç, iki takımın 5 ban + 5 yuvası, rol filtreli ve aramalı havuz, seç → onayla (yanlış tıklama hamle değil). Renk koltuktan: `blueTeam === seat` (renkler her maç değişir). Sıra tablosu Domain'le aynı (test: 20 adım, takım başına 5+5). |
| Swap ekranı | `screens/SwapBoard.tsx` | Pick sırası yuva sırası; iki yuvaya tıkla → `SwapRoles`. Rol dışı yuvada "rol dışı −%X · oynak" (değer `/api/champions`'tan, §8.17). Rakibin dizilimi ve kilit durumu görünür (sunucu ikisini de yollar). Kilitle ya da süre dolsun. |
| Koltuklar ve hükmen | `screens/LobbyScreen.tsx` `Seats` | Gerçek bağlantı durumu (hub). Hükmen sayacı Domain'deki koşulla: seri başladı (`games > 0` ya da draft var), oyuncu yok, rakip bağlı → `absentSince + 2 dk`'ya geri sayım. |
| Skor gizliliği | `live/reveal.ts` | Lobi başına "kaç maçın sonucu açıldı" `sessionStorage`'da (yenilemede izlenen maç tekrar gizlenmez). Skor sadece açılmış maçlardan; seri kazananı son maç açılınca (hükmen ise hemen). 5b'de "sonucu göster" düğmesi açar, 5c'de oynatıcının bitişi. |
| Geliştirme rakibi | `web/scripts/rakip.mjs` (`npm run rakip`) | Tek başına test için otomatik oynayan ikinci oyuncu: `-- <link>` katılır, `-- --yeni bo3 [--fearless]` lobi açıp linki yazar. Gerçek istemci gibi gateway'den (ya da `--gateway http://localhost:5173` ile Vite proxy'sinden) geçer; sunucuya özel kod yok. Ban rastgele, pick sıradaki yuvanın rolünden, swap'ta olduğu gibi kilitler. Oyunun bilgisayar rakibi değil (§14 açık soru ayrı). |

Testler: Vitest (18): revision, saat farkı ve kalan süre, draft sırası, renk, sıra, kullanılamayanlar, yuvalar, rol dışı ceza, gizli skor. Uçtan uca (iki `rakip` birbirine karşı): bo3 gateway üzerinden (2 maç, 40 adım, swap, kilit, seri sonu, iki tarafta aynı maç kimlikleri ve skor; replay linkleri 200), bo1 Vite proxy'si üzerinden (WebSocket proxy'si). Reddedilen hamle yok. Arayüzün kendisi tarayıcıda gözle denenmedi.

Kalan (5c): maç oynatıcısı (harita, log, HUD, karne), `/m/{id}` sayfası, oynatma bitince sonucun açılması.

### 8.19 Uygulama: 5c (maç oynatıcısı, karne, tekrar izleme sayfası)

**Bir karenin yolu:** `requestAnimationFrame` → oyun saati `T += geçen gerçek süre × hız × 20` (kare başına en fazla 0,1 sn: arka plandaki sekme dönünce sıçramasın) → `stateAt(replay, T)` (skor, ejder, kaybedilen kuleler, ölüler, log, altın farkı) → her şampiyon için `placement(...)` → SVG. Olay "uygulanmaz", T'ye kadar olanlar sayılır: sona atla, baştan izle ve hız değişimi aynı fonksiyondan; mantık React'tan bağımsız ve testli.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Belge tipleri | `web/src/match/types.ts` | `MatchReplay.cs` ile birebir (olay birleşik tipi `type` alanıyla). Kule `side` = yıkan taraf; kaybeden karşı taraf sayılır. |
| Kadro ve roller | `timeline.roster` | Belgede rol yok: `goldFrames[0]` yuva sırasıyla gelir (mavi top…support, sonra kırmızı). Bu sıra sözleşmedir (motor `MatchRun.Gold.RecordGoldFrame`); değişirse oynatıcı rolleri yanlış yerleştirir. |
| Konumlar | `match/positions.ts`, `geometry.ts` | Prototipin kuralları, öncelik sırasıyla: ölü → üs; objektif (−22…+5 sn) → çukur; kuşatma (lead/tail) → savunanın üssü önü; `move` → koridor ön hattı ya da nehir; `split` → rakibin dış kulesi; recall (oyuncu başına kaydırılmış 270 sn periyot) → üs; yoksa rolün yeri (ormancı kamplar, 14. dk'dan sonra bot ikilisi mid, 25. dk'dan sonra top yan koridor). Ön hat v1'in koridor puanı yerine **kaybedilen kulelerle** kayar (belgede koridor puanı yok). Yumuşatma CSS `transition: transform 0.3s`. |
| Nehir | `geometry.ts` | Sol üstten sağ alta (çukurlardan geçer, mid'e dik). Prototip nehri mid'le aynı köşegene çiziyordu. |
| İşaretler | `MapView.Pops` | T'den türetilir (zamanlayıcı yok): olaydan sonraki 25 oyun sn. Kill işareti öldürenin yanında (kurban o anda üsse taşınmış olur). |
| HUD | `MatchPlayer` | Kill, saat, altın farkı (`goldDiffAt`: dakika kareleri arasında doğrusal), ejder, kule. İhtimaller (%) varsayılan gizli (§0), "Matematiği göster" açar. |
| Karne | `match/MatchReport.tsx` | Kazanan (koltuk biliniyorsa "Kazandın/Kaybettin"), dakika, bitiş türü, son savaş ihtimali; iki takımın altın kaynakları; kurallar etkiye göre (ilk 12, çubuk en büyüğe oranla); hiper taşıyıcılar; rol dışı kumarlar. Oynatma bitince açılır. |
| Lobide | `screens/LobbyScreen.tsx` `GameViewer` | Oynanmış ama izlenmemiş ilk maç kendiliğinden açılır (MatchReady'nin belgesi; sayfa yenilendiyse GET). Bitince (ya da sona atla) skor açılır, oynatıcı karneyle açık kalır, "Kapat" → seri paneli ve "Hazırım". Eski maçlar "tekrar izle" (skoru etkilemez) ve paylaşım "link"i. 5b'deki geçici "sonucu göster" kalktı. |
| Paylaşım sayfası | `pages/ReplayPage.tsx` | `/m/{id}`: `useReplay` → GET; koltuk yok, sonuç "Mavi kazandı". |
| Belge kaynağı | `match/useReplay.ts` | Elde varsa (MatchReady) onu, yoksa bir kez GET (belge dondurulmuş, değişmez). |

Testler (Vitest, 31): gerçek bir maç belgesi (`match/__fixtures__/match.json`, iki geliştirme rakibinin oynadığı) üzerinden zaman çizelgesi (başta sıfır, sonda belgedeki kill sayısı, log sırası ve süzgeci, ölü → yeniden doğma, kule kaybeden tarafa, altın aradeğeri, kadro), konumlar (ölü üste, objektifte yaşayanlar çukura 60 px içinde, ön hat kayması), çizim duman testleri (`renderToString`: 10 şampiyon, 18 kule, sonda yıkık kule sayısı, karne koltuğa göre). Arayüz tarayıcıda gözle denenmedi.

Kalan: 6. adım (Docker + CI). Oynatıcıda geri sarma çubuğu ve gerçek hareket tablosu (`transitions.json`, v0.2) yok.

### 8.20 Uygulama: 6 (Docker, Caddy, SQLite yedeği, CI)

**Bir isteğin yolu (konteynerde):** tarayıcı `https://alan-adı/l/{kod}` → **caddy** (443, TLS'i çözer; `X-Forwarded-For` = bağlanan IP, istemcinin gönderdiğini yok sayar; `X-Forwarded-Proto: https`) → `edge` ağında **gateway:8080** (Caddy'nin sabit IP'si `172.28.0.10` güvenilen proxy: istemci IP'si ve şema başlıktan alınır; rate limit, JWT, güvenlik başlıkları, `wwwroot`) → `internal` ağında **api:8080** (paylaşılan sır) → `matches` volume'unda `/data/matches.db`.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| İmajlar | `src/LolDraft.Api/Dockerfile`, `src/LolDraft.Gateway/Dockerfile` | Çok aşamalı: SDK'da derle, `aspnet:10.0`'da çalıştır (SDK, kaynak kod, Node imaja girmez). Önce sadece `.csproj`/`package*.json` kopyalanır: kod değişince restore/`npm ci` katmanı önbellekten gelir. Gateway'de üçüncü aşama: `web/` Node'da derlenir, `dist` → `/app/wwwroot` (§8.17). Bağlam repo kökü; `.dockerignore` sırları (`.env`), veritabanlarını, `bin/obj/node_modules`'ı ve oyunla ilgisiz klasörleri dışarıda tutar (`data/`'dan sadece `champions.json`). |
| Kullanıcı | Dockerfile'lar, `deploy/backup/Dockerfile` | Root değil: aspnet imajının `app` kullanıcısı (1654). Yedekçi de 1654 (WAL'da okuyucu da `-shm`'e yazar). `/data` iki imajda da 1654'ün: boş volume ilk bağlandığı konteynerdeki klasörün sahibini devralır, hangisi önce bağlarsa bağlasın doğru olur. |
| Sertleştirme | `docker-compose.yml` | Hepsinde `cap_drop: ALL`, `no-new-privileges`; .NET ve yedekçi `read_only` kök dosya sistemi (+ `/tmp` tmpfs). Caddy'ye `NET_BIND_SERVICE` geri verilir: ikilisi bu yetkiyle işaretli, bounding set'ten düşerse hiç başlamaz. |
| TLS | `deploy/Caddyfile` | Karar §1. `SITE_ADDRESS=localhost`: Caddy kendi iç CA'sıyla sertifika üretir; gerçek alan adında Let's Encrypt'ten alır ve yeniler (`caddy-data` volume'u silinmesin: sınırlara takılır). `Server` ve `Via` başlıkları silinir; `encode zstd gzip` (gateway sıkıştırmıyordu). WebSocket ek ayarsız geçer. |
| Güvenilen proxy | compose `Gateway__TrustedProxies__0` | Docker IP'leri her açılışta değişebilir; `edge` ağı sabit alt ağlı (`172.28.0.0/24`), Caddy sabit IP'li. Gateway kodu değişmedi (§8.14'teki "liste boşsa hiçbirine güvenme" kuralı aynı). Doğrulama: HSTS debug logu "localhost hariç" diyor; bu kontrol `IsHttps`'ten sonra gelir, yani `X-Forwarded-Proto` kabul edildi. Not: ASP.NET HSTS'i `localhost`'a hiç yollamaz (`ExcludedHosts`), gerçek alan adında yollar. |
| Host listesi | compose `AllowedHosts: ${SITE_ADDRESS}` | Production'da `*` ile gateway açılmaz (§8.10). Bilinmeyen SNI'ya Caddy TLS el sıkışmasını yapmaz; Host'u uymayan istek gateway'e ulaşmaz. |
| Ağlar | compose `networks` | `edge` (caddy, gateway), `internal: true` (gateway, api): api'nin dışarıya portu yok, internete çıkışı da yok (bir bağımlılık dışarı bağlanmaya çalışsa bile). Yedekçi `network_mode: none`. |
| Yedek | `deploy/backup/backup.sh` | `sqlite3 .backup` (SQLite'ın yedek API'si; `cp` yazma anına denk gelirse ya da veri WAL'daysa yarım kopya verir). Geçici ada yazılır, `PRAGMA integrity_check` = ok ise asıl adını alır; en yeni `BACKUP_KEEP` kalır. Açılışta bir kez, sonra `BACKUP_INTERVAL_HOURS`'ta bir (cron yerine `sleep` döngüsü: root olmadan çalışır). Elle: `docker compose run --rm backup once`. Yedekler aynı makinede: disk giderse gider; makine dışına kopyalama sunucu kurulurken (açık iş). |
| Geri yükleme | aşağıda | `docker compose stop api` → `docker compose run --rm --no-deps --entrypoint sh backup -c 'rm -f /data/matches.db-wal /data/matches.db-shm && cp /backups/matches-<zaman>.db /data/matches.db'` → `docker compose start api`. Eski `-wal`/`-shm` silinmezse SQLite onları yeni dosyaya uygulamaya çalışır. |
| Sırlar | `.env.example` → `.env` | Compose `${GATEWAY_SECRET:?…}` ile eksikse hiç başlamaz; uygulamalar da zayıfsa açılmaz (§8.6). `.env` gitignore'da (`!.env.example` istisnası) ve `.dockerignore`'da. |
| Satır sonu | `.gitattributes` | `*.sh` ve `Caddyfile` LF: bu makinede `core.autocrlf=true`; CRLF'li betik konteynerde `/bin/sh^M` ile başlamaz. |
| CI | `.github/workflows/ci.yml` | Push (main) ve PR: .NET restore/build/test (SDK `global.json`'dan), web `npm ci` + lint + test + build, ikisi geçerse üç imajın derlemesi. İmaj bir yere gönderilmez; sır gerekmez. Veri hattı CI'da yok (Riot anahtarı ister). |
| Bilinen gürültü | api/gateway logu | "DataProtection: ephemeral key repository" uyarısı: kimlik doğrulama paketi DataProtection'ı kaydeder ama hiçbir şey onunla şifrelemiyor (cookie yok, token JWT). Zararsız; bir gün cookie gelirse anahtarlar volume'a alınmalı. |

Çalıştırma: `cp .env.example .env` (iki sırrı `openssl rand -base64 48` ile doldur) → `docker compose up -d --build` → https://localhost (ilk seferde tarayıcı iç CA'yı tanımaz; uyarıyı geç ya da `docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt .` ile kökü güvenilenlere ekle). Geliştirme rakibi: `NODE_EXTRA_CA_CERTS=<root.crt> npm run rakip -- --yeni bo1 --gateway https://localhost`. Windows curl'ü (schannel) iç CA'da iptal listesi arar: `--ssl-no-revoke`.

Doğrulama (elle, 2026-11-13): üç imaj derlendi, dört konteyner ayakta; HTTP → 308 HTTPS; `/l/x` index.html + CSP + `no-cache`, `/assets/*.js` `immutable` + zstd, portre 200, olmayan dosya 404, beyaz liste dışı `/api/...` 404, tokensiz lobi 401, `Server`/`Via` yok; iç ağdan sırsız istek API'de 404; iç ağdan internete çıkış yok. İki geliştirme rakibi Caddy'nin TLS'i üzerinden bo1 oynadı (REST + WebSocket). `compose down` + `up` sonrası replay birebir aynı. Yedek: açılışta ve elle alındı, integrity ok, maç içinde; geri yükleme provası (veritabanı silinince 404, yedekten sonra 200); rotasyon (`BACKUP_KEEP=1`). CI adımları Linux konteynerlerinde: .NET 408 test, web lint + 31 test + build geçti. GitHub'da henüz koşmadı (ilk push'ta).

Kalan: sunucuya kurulum (alan adı, `SITE_ADDRESS`, yedeklerin makine dışına kopyası), rejoin, tarayıcıda gözle deneme (harita ve hareket değişecek, sonraya).

### 8.21 Uygulama: H4 (80'lik havuzun ürün tarafı)

H1-H3 havuzu ve motoru 80 şampiyona taşıdı (DENGE.md faz H); H4 bunu oyuncuya ulaştırır.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Portreler | `web/public/champions/`, `npm run icons` | 40 yeni portre, Data Dragon 16.22.1. Eski 40'la aynı yama: betik hepsini yeniden indirdi ama eski dosyalar bayt bayt aynı, git'te sadece 40 yeni dosya. Kontrol: `champions.json`'daki 80 kimliğin hepsinin portresi var, fazla dosya yok. Yeni şampiyon eklenince aynı komut (eşleşmeyen ad olursa betik durur). |
| Fearless bo5 | `web/src/pages/HomePage.tsx` | Ön yüzdeki `fearlessBlocked` kilidi ve "havuz yetmiyor" notu kalktı; her format fearless'la açılır. Sunucu değişmedi: `Series.Start` havuz kontrolü boyuttan hesaplıyor (80 − 4 × 10 = 40 ≥ 20, §8.3), `LobbyEndpointsTests` bo5 + fearless'ı zaten kabul ediyordu. Havuz bir gün küçülürse ön yüz seçtirir, sunucu `pool_too_small` ile reddeder; hata mesajı sayfada görünür. |
| K13 kombo | `src/LolDraft.Engine/Simulation/TeamRules.cs` | Tablo 7 → 15 ikili (liste ve ölçüm DENGE.md faz H4). `Combos` `private` → `internal`: test tabloyu havuzla karşılaştırabilsin. |
| Kombo testi | `TeamRulesTests.Kombo_tablosundaki_her_sampiyon_havuzda_var` | Kombo kimlikle eşleşir; yazım hatalı bir kimlik (ör. `"kaisa"` yerine `"kai'sa"`) hiç tetiklenmez ve kimse fark etmez. Test repo kökünü yukarı yürüyerek bulur, `data/champions.json`'daki kimlikleri okur; tablodaki her kimlik havuzda olmalı, ikili tekrarlanmamalı. |

Doğrulama: .NET Domain 102, Engine 186 (+1 kombo testi), Api 82, Gateway 50; web lint + 31 test + build. Denge: 20.000 draft önce/sonra, genel göstergeler değişmedi (DENGE.md faz H4).

Kalan: havuzun geri kalanı (~90), aynı yol (H1-H4).

### 8.22 Uygulama: havuz parti 1 (80 → 125)

Yol H1-H4'le aynı, sırası değişti: taslak önce **geçici havuz dosyasında** ölçülür (`--champions <dosya>`), onaydan sonra `data/champions.json`'a yazılır. Böylece kullanıcı etiketleri ölçüm sonuçlarıyla birlikte görür, onaylanmamış veri repoya girmez.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Taslak | geçici betik (repoya girmez) | 45 şampiyon, her biri §16.2 biçiminde; havuzda olanı tekrar eklerse durur. Geçici havuz = 80 + 45 → `--check` ve 30.000 draft. Ölçümle 3 düzeltme ve kullanıcının 3 değişikliği (DENGE.md parti 1). |
| Havuza yazma | `data/champions.json` | Yeni kayıtlar kendi koridor grubunun sonuna, dosyanın 3 satırlık kompakt biçiminde; dosya yeniden biçimlenmez. Diff'te silinen sadece not satırı ve Senna'nın satırı (sona virgül). Yazılan 125 kayıt taslakla birebir karşılaştırıldı. |
| Portreler | `web/public/champions/` | `npm run icons`: 45 yeni, eski 80 aynı yama (16.22.1) ve bayt bayt aynı; 125 kimlik = 125 portre. |
| K13 | `TeamRules.cs` | +2 ikili (Lucian + Nami, Kog'Maw + Lulu) → 17. Havuz eşleşme testi (§8.21) yenileri de denetler. |
| Sayıya bağlı test | `ChampionEndpointsTests` | 80 → 125 (test adı da). Lobi testi ve HomePage'deki havuz hesabı yorumları 125'e göre (40 kilit, 85 kalır). |

Doğrulama: .NET Domain 102, Engine 186, Api 82, Gateway 50; web lint + 31 test + build; `--check` 2 bilinçli uyarı (Kayle, Nilah).

Kalan: parti 2 (~45: Locke, Zaahen, Yunara için kit bilgisi kullanıcıdan; Ambessa, Pantheon, Zoe, Hwei, Aurora, Ryze, Rek'Sai…).

### 8.23 Uygulama: havuz parti 2 (125 → 170)

Yol §8.22'yle aynı (taslak geçici havuzda ölçülür, onaydan sonra yazılır). Farklar:

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kapsam | `data/champions.json` | Kalan 45'in hepsi; Locke, Zaahen, Yunara dışarıda (kullanıcı kararı, DESIGN.md §1). Not satırı artık "gerçek oyundakilerin hepsi, üçü hariç" diyor. Bu partide adc grubuna kayıt eklenmedi (saf nişancı kalmadı), yazma betiği boş grubu atlar. |
| Ölçüm hassasiyeti | denge aracı | 170'lik havuzda 30.000 draft şampiyon başına ±2,0 veriyordu: bandın kenarındaki %55,3'ler gürültüden ayrılmıyor. Ölçüm 60.000 draft'a çıktı (±1,0-1,4). |
| Portreler | `npm run icons` | İlk çalıştırma ağ hatasıyla yarıda kesildi (yeni dosya yazılmadı, eskilere dokunulmadı); ikinci çalıştırma 170'in hepsini indirdi. Kontrol: 170 kimlik = 170 portre, eskiler bayt bayt aynı, şüpheli küçük dosya yok. Betik zaten "eşleşmeyen olursa dur" diye yazılı; ağ hatasında da durur, yarım dosya bırakmaz. |
| K13 | `TeamRules.cs` | +1 ikili (Zeri + Yuumi) → 18. |
| Sayıya bağlı test ve yorumlar | `ChampionEndpointsTests`, `LobbyEndpointsTests`, `HomePage.tsx` | 125 → 170 (bo5 fearless: 40 kilit, 130 kalır). |

Doğrulama: .NET Domain 102, Engine 186, Api 82, Gateway 50; web lint + 31 test + build; `--check` 2 bilinçli uyarı (Kayle, Nilah). Denge DENGE.md parti 2.

Kalan: Locke, Zaahen, Yunara (kit bilgisiyle); bant dışındakiler için denge turu (DENGE.md parti 2 sonu).

### 8.24 Uygulama: koltuğa geri dönme (rejoin) ve 2 saatlik lobi ömrü

**Sorun:** token sekmeye bağlı (`sessionStorage`). Sekmeyi kapatıp linki yeniden açan oyuncu "Katıl" görüyordu, katılmak `lobby_full` alıyordu ve 2 dk sonra seri hükmen gidiyordu.

**Akış (adım adım):**
1. Lobi açılınca ya da katılınca bilet bir koltuk anahtarı taşır: `{code, seat, token, rejoinToken}`. Anahtar 32 bayt CSPRNG, base64url 43 karakter. Lobi sadece SHA-256 özetini tutar (`RejoinKey`).
2. İstemci token'ı `sessionStorage`'a, anahtarı yazıldığı anla birlikte `localStorage`'a yazar.
3. Oyuncu linki yeniden açar: sekmede token yok, anahtar var → `POST /api/lobbies/{code}/rejoin { rejoinToken }`.
4. Lobinin kilidi altında özet eşleşir → anahtar yenisiyle değişir → aynı `PlayerId` ve koltuk için yeni JWT + yeni anahtar. İstemci ikisini yazar, hub'a bağlanır (bağlanınca "yok" sayacı durur).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Lobi ömrü | `Domain/Lobby.cs` (`MaxLifetime`, `CreatedAt`) | Açılıştan 2 saat sonra kapanır, hamle sayacı sıfırlamaz (hareketsizlik kapanışından farkı). Mevcut kapanış yolu: depodan silinir, `LobbyClosed`. Oynanmış maçlar SQLite'ta, `/m/{id}` çalışır. JWT de 2 saat: lobi içinde hiç dolmaz, token yenileme gerekmez. Kapanış metni sebebi söyler. |
| Anahtar özeti | `Domain/RejoinKey.cs` | Domain kriptografi bilmez: opak, karşılaştırılan değer. `ToString` özeti yazmaz (log/hata mesajı). |
| Anahtarın verilmesi | `Lobby.AssignRejoinKey` | `Create`/`Join` imzası değişmedi (19 test çağrısı); Application oturtmayla aynı kilit içinde, hemen ardından çağırır. Açan için depoya eklenmeden önce. Yeni anahtar eskisini geçersiz kılar. |
| Eşleşme | `Lobby.Rejoin` | Tek kullanımlık: kullanılan anahtar yenisiyle değişir. Görünür durum değişmez (sürüm artmaz), hareketsizlik sayacı sıfırlanır. Yanlış anahtar hiçbir şeyi değiştirmez. |
| Üretim ve özet | `Application/Lobbies/RejoinSecrets.cs` | SHA-256, tuzsuz ve hızlı: anahtar rastgele 256 bit, sözlük ya da kaba kuvvet yok. Biçimi bozuk anahtar (43 karakter base64url değil) özetlenmeden reddedilir. |
| Uç nokta | `Api/Lobbies/LobbyEndpoints.cs` | Token istemez (token'ı kaybeden içindir). Anahtar gövdede (URL'de olsa loglara düşerdi). Hata: yanlış, kullanılmış, başka lobinin ya da bozuk anahtar 403 `rejoin_rejected`; lobi yok 404. Ayrı kod bilgi sızdırmaz: lobi kodu zaten gizli, kodu bilen "katıl" ile varlığını öğrenebilir. |
| Gateway | `appsettings.json` `lobby-rejoin` | Rota önceden hazırdı: JWT istemez, katılmayla aynı hız sınırı (dakikada 10). Gövde loglanmaz. |
| İstemci | `web/src/session.ts`, `pages/LobbyPage.tsx` | Token yok + anahtar var → kendiliğinden geri dönüş ("Koltuğuna dönülüyor…"). StrictMode efekti iki kez çalıştırır: ikinci istek kullanılmış anahtarı yollar ve anahtar silinirdi; `ref` ile bir kez. Sunucu reddederse (`rejoin_rejected`, `lobby_not_found`) anahtar silinir, "Katıl"a döner; ağ hatasında anahtar kalır, düğme "Koltuğuna dön" (tekrar dene). 2 saatten eski anahtar okunmaz ve her kayıtta temizlenir (localStorage'da birikmez). Lobi kapanınca ikisi de silinir. |
| Eski token | — | Geri dönüşte eski JWT süresi dolana kadar geçerli (karar): iki sekme aynı koltukta zaten destekleniyor (bağlantı sayımı). |

Doğrulama: Domain 110 (+1 ömür, +7 rejoin), Api 92 (+10: anahtar biçimi ve ayrılığı, aynı oyuncu/koltuk, eski token geçerli, tek kullanımlık, başka lobinin/uydurma/bozuk/boş anahtar, olmayan lobi), Gateway 51 (+1 uçtan uca: tokensiz rejoin, yeni token gateway'den geçer), Engine 186; web 35 (+4: sekme kapanınca kalır, yenisi yazılır, 2 saat, bozuk kayıt) + lint + build. Tarayıcıda elle deneme yapılmadı.

### 8.25 Uygulama: maç ekranında gerçek harita

**Kavram:** kendi çizdiğimiz düz harita (çapraz nehir, köşeli koridorlar) yerine Summoner's Rift görseli. Görsel tek başına yetmez: kuleler, çukurlar, koridor yolları ve kamplar görseldeki gerçek yerlerine oturmalı, yoksa ikonlar duvarın içinde yürür.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Görsel | `web/scripts/fetch-champion-icons.mjs` → `web/public/map/map11.png` | Data Dragon `img/map/map11.png` (512×512), portrelerle aynı yamadan, aynı komutla (`npm run icons`); kaynak `SOURCE.txt`. Tarayıcı Riot'a gitmez, CSP değişmez (`img-src 'self'`); gateway diğer statik dosyalar gibi bir gün önbellekle sunar. Bu yamada görsel sadeleştirilmiş, düz renkli minimap (bej koridor, mavi nehir, siyah duvar): ikonlar için okunur zemin. SVG'de hafif karartılır (`brightness 0.8`). |
| Koordinat | `web/src/match/geometry.ts` `riot(x, y)` | Görselin kapsadığı Riot alanı x -120…14870, y -120…14980 (zone-painter'la aynı; y ters). |
| Kuleler | `TOWERS` | Elle tahmin değil veri: 300 timeline'daki `BUILDING_KILL` konumları; her kule her maçta birebir aynı noktada. Gerçekte kule koridorun kenarında durur; kullanıcı isteğiyle şeridin ortasına alındı: görselde koridora dik taranıp yol renkli şeridin (koridor `(145,154,111)`, üs içi yol `(115,150,159)`) orta noktası bulundu (şerit ~38 birim; kayma 1-15). Koridor boyunca yer aynı. Mid dış kuleler nehir kavşağında (şerit ~70, geniş): mid'in orta çizgisine (x + y = 600) izdüşürüldü. |
| İnhibitörler | `INHIBITORS` | Üs kulesinin arkasında; konum aynı yoldan (veri + şerit ortası). Motorda üs kulesiyle inhibitör tek kademe (tier 2; log "…inhibitörünü yıktı"): kademe düşünce ikisi birlikte yıkık. Ayrı durumu olmadığı halde gösterilmesi bu yüzden "ekrandaki her şeyin motorda karşılığı var" ilkesine uyar. |
| Çukurlar, nehir, kamplar | `PIT`, `RIVER_SPOT`, `CAMPS` | Çukurlar `ELITE_MONSTER_KILL` medyanı (ejder 1047, Baron 304 olay); Herald ve Baron aynı çukur. Nehir noktaları mid ile çukur arası. Kamplar dört tane (mavi buff, kurtlar, kuşlar, kırmızı buff), Riot koordinatından. |
| Koridor yolları | `LANE_PATH` | Şeridin ortasından, kulelerin ve inhibitörlerin içinden geçer (şampiyonlar da ortada yürür). Top/bot köşesi keskin L değil, görseldeki yuvarlatılmış yay: koridor piksellerinde mesafe dönüşümü (pikselin kenara uzaklığı), köşeden çıkan ışınlar boyunca en uzak nokta = şeridin ortası; her köşede 9 nokta. İlk keskin L (x 50 / y 48 kesişimi) lane fazındaki şampiyonları şeridin dış kenarına itiyordu (lane fazı köşe civarında geçer; s = 0,5 yayın tepesi). Ölçüm: top/bot koridorundaki 1247 konum şerit ortasının ortalama %84'ünde, en kötü %76'sında (≤ 5 birim). |
| Kule yeri (s) | `TOWER_S` | Koridor başına (eskiden iki taraf için tek dizi); kule noktasının yola izdüşümünden hesaplanır. Dış kuleler 0,38-0,39 (eskiden sabit 0,38): ön hat mantığı (`laneFront`) aynı kaldı. Split konumu tek değişen kullanım (`TOWER_S[taraf][koridor][0]`). |
| Koridor içi kaydırmalar | `positions.ts` | Hareket olayında `(+6, +6)` ve split'e cevap verende `(+10, +10)` çapraz kaydırma vardı: düz haritada zararsız, top/bot'ta şampiyonu şeridin kenarına itiyordu. Artık koridor boyunca (s'de) kaydırılır. Mid'deki bot/destek yan yana kaydırması (`±9, ±9`) mid'e dik, şeridin içinde: kaldı. |
| Çizim | `MapView.tsx`, `index.css` | Zemin, nehir, koridor çizgileri ve çukur etiketleri kalktı (görselde var). Görsel yüklenemezse koyu zemin kalır. |
| Kule, inhibitör ve nexus ikonu | `web/public/map/tower.png`, `inhibitor.png`, `nexus.png`; `MapView` `TINT` | Oyunun minimap ikonları (64×64, gri). Data Dragon'da yok: CommunityDragon `game/assets/ux/minimap/icons`, Data Dragon sürümünden türetilen yama klasörüne sabit (16.22.1 → `16.22`; `latest` her yamada değişir). Takım rengi SVG renk matrisiyle (gri × takım rengi; siyah kenar korunur, renkler 1'in üstünde çarpanla açılır). Boyutlar (harita birimi): kule 26 (şampiyon ikonuyla aynı; ilk 20 küçük kaldı), inhibitör 22, nexus 34 üs noktasında; yıkılan kule ve inhibitör %25 opak (`map-tower down`, `map-inhibitor down`; render testi ikisini ayrı sayar). Not: bu makinede Windows curl'ü (schannel) CommunityDragon'da TLS hatası verir; betik Node `fetch` kullanır, etkilenmez. |

Doğrulama: noktalar görselin üstüne çizilip gözle kontrol edildi (çukurlar çukurda, kuleler koridorda, kamplar açıklıkta); web 35 test + lint + build. Örnek maç geliştirme rakipleriyle oynatıldı (`/m/{id}`).

### 8.26 Uygulama: şampiyonlar yürür (hareket katmanı)

**Sorun:** şampiyonlar kavgalara ışınlanıyordu. Konum her an `placement()`'tan "şu an nerede olmalı" diye anında geliyordu (ör. ejderden 22 sn önce herkes çukurda). Tek yumuşatma 0,3 sn'lik CSS geçişiydi, 1x'te 20 oyun sn/gerçek sn akarken bu ~6 oyun sn'de haritayı yarılamak demekti; geçiş de düz çizgideydi, duvarların içinden.

**Kavram:** `placement()` artık **hedef**; şampiyon hedefine haritada, duvardan geçmeyen yoldan, oyun hızında **yürür**. Güzergâh maç başına bir kez hesaplanır; ekrandaki konum o güzergâhın T anındaki noktası (saf: geri sarma, hız değişimi bedava).

```
placement() her saniye  ──▶  duraklar (aynı hedef sürdükçe tek durak: [başlangıç, bitiş], nokta, tür, en geç varış)
                                  │
                                  ▼
                  durak durak yürüyüş planı (nav.ts: ızgarada yol, 13,8 birim/sn)
                  olay durağı: başlangıç − yol süresi'nde yola çık; yetişemezse ≤ 2 kat hızlan
                                  │
                                  ▼
                  poseAt(güzergâh, T) → nokta, ölü mü (+ beklerken hafif kıpırdanma)
```

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Yürünebilir ızgara | `web/scripts/build-navgrid.mjs` (`npm run navgrid`) → `web/src/match/navgrid.json` | Görselde duvar siyah, gerisi (koridor, orman yolu, nehir, üs) yürünebilir: parlaklık eşiği (en büyük kanal > 30). 5 birimlik hücre, 120×120 (koridor ~7-8 hücre); yürünebilir %65,7. PNG bağımlılıksız çözülür (Node `zlib`). Satırlar `.`/`#` metin: diff'te okunur. Görsel değişirse betik yeniden koşar. |
| Yol bulma | `web/src/match/nav.ts` `route()` | İki nokta aynı koridorun orta çizgisine ≤ 8 birimse yol koridorun kendisi (`laneSlice`: şeridin tam ortası, köşede yay). Değilse A*: adım bedeli uzunluk × (1 + 2 / duvara uzaklık) (mesafe dönüşümü; duvar dibi ortadan ~2 kat pahalı → yol ortadan geçer), çapraz adım iki duvar arasından kayamaz, tahmin kuş uçuşu × 1,5 (aramayı daraltır; ilk hesap 444 → ~300 ms). Sonra Chaikin yumuşatma + Douglas-Peucker. Hücre çiftine göre önbellek (kamp turları, üsse dönüşler tekrar eder). |
| Durak noktası | `settle()` | Hedef noktaların bir kısmı (çukur çevresi dizilim, kuşatma noktası) duvara düşüyordu (örneklerin ~%2'si): durak, duvara en az 2 hücre uzak en yakın yere oturur. Beklerken kıpırdanma da böylece duvara taşmaz. |
| Hız | `movement.ts` `WALK_SPEED`, `MAX_BOOST` | LoL ~345 birim/sn → 13,8 harita birimi/oyun sn (üsten top dış kulesine ~30 sn). Olaya yetişemeyen en fazla 2 kat hızlanır (kullanıcı kararı; koşma/hayalet/iksir yerine). Örnek maçta objektif anında yaşayan 90/90 şampiyon çukurda. |
| Zamanında yola çıkma | `buildTrack` | Olay durağı (`kind: 'event'`, `deadline` = olayın saniyesi) için çıkış = durak başlangıcı − yol süresi: şampiyon kendi koridorundan erken ayrılır, nehirden gelir (rotasyon). Boşta durağına (koridor, kamp) başlangıcında çıkılır; yolda yeni hedef gelirse yürüyüş orada kesilip yeni hedefe dönülür. Olay sürerken (`floor`) ayrılmaz. |
| Ölüm | | Öldüğü yerde silik kalır (eskiden üsse ışınlanırdı); yeniden doğunca üste belirir, yürüyerek döner. |
| Recall | `RECALL_CHANNEL` | 8 sn yerinde kanal, sonra üsse ışınlanır (oyundaki gibi), sonra yürür. Ölüm recall'u keser. Güzergâhta tek "sıçrama" türü: recall ve doğma, ikisi de kendi üssüne (test). |
| Beklerken | `poseAt`, `IDLE_SWAY` | Hedefte dikilen ikon cansız duruyordu: 3,5 birimlik yavaş salınım, şampiyona göre evreli; varınca ve çıkmadan 3 sn önce söner (yürüyüşe atlamaz). |
| Hedef türleri | `positions.ts` `PlacementKind`, `deadline` | `placement()` mantığı aynı (öncelik sırası, pencereler); sadece her hedefe tür (`dead`, `event`, `recall`, `idle`) ve olaysa en geç varış eklendi. |
| Çizim | `MatchPlayer.tsx`, `MapView.tsx`, `index.css` | Güzergâhlar `useMemo` ile maç başına bir kez (~0,2-0,3 sn, maç açılırken); her karede `poseAt`. CSS `transform` geçişi kalktı (konum zaten her karede doğru; geçiş ikonu geride bırakırdı), sadece ölünce solma. |
| Karar anlarıyla uyum | | Güzergâh sadece bilinen olaylardan kurulur, hareket katmanı olay türlerini bilmez (sadece hedef + tür + en geç varış). Maç içi karar anları gelince (DESIGN §4.10) yeni olaylar eklenir, güzergâh yeniden kurulur; motorun sonucu karardan en az yürüme süresi kadar sonraya koyması yeter. |

Doğrulama: `movement.test.ts`: yol boyunca her birim yürünebilir; maç boyunca hiçbir an duvarda değil; ardışık 0,5 sn arası koşma hızını aşan tek sıçrama kendi üssüne; objektif anında yaşayanlar çukurda; ölen öldüğü yerde, doğunca üste; saflık. İki maçta güzergâhlar haritaya çizilip gözle kontrol edildi (orman yolları, nehirden rotasyon, koridor ortası). Web 41 test + tsc + lint + build.

### 8.27 Uygulama: draft ekranı (turnuva yayını görünümü)

**Kavram:** draft ekranı çalışıyordu ama bir bakışta okunmuyordu: kimin sırası, ne kadar süre kaldı, ne seçildi. Yayın gibi: üstte süre ve sıra, iki yanda takımlar büyük kartlarla, seçim anı görünür bir an. Sadece görünüm; mantık (seçim, onay, hata, kurallar sunucuda) aynı, sunucu değişmedi.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Üst bant | `DraftBoard.tsx` `StepTimer`, `.draft-head` | Takım adları iki yanda (sıradaki parlak, diğeri soluk), ortada evre + "Sıra sende: PICK" + büyük sayaç. Altında sıradakinin renginde boşalan süre çubuğu (adım 30 sn = Domain `DraftTimings.Default`; kırmızı sıradayken sağda durur). Son 5 sn sayaç ve çubuk kırmızı, sayaç nabız. Sayaç 4 kez/sn, çubuk CSS geçişiyle akar. |
| Ban şeridi | `BanStrip` | Bandın altında: mavinin 5 ban'ı solda (mavinin üstünde), kırmızınınki sağda, ayna gibi (ilk ban en sağda); 40 px. İlk sürümde burada 20 adımlık karışık sıra şeridi vardı (mavi/kırmızı, ban/pick iç içe) ve ban'lar takım sütunlarında da duruyordu; kullanıcı isteğiyle şerit sadece ban'lar oldu, sütundaki tekrar kalktı (pick'ler zaten kartlarda). Sıradaki ban yuvası parlar. |
| Pick kartları | `PickCard`; `web/public/champions/splash/{id}.jpg` | Data Dragon yatay "centered" splash (1280×720, temel kostüm; karakter ortada). İlk sürüm dikey yükleme görseliydi (308×560): ~3:1 yatay karttan kesilen şeritte karakterin sadece bir dilimi kalıyordu (Galio'da gövde); centered splash'te karakter bütün. Kartta `object-position: center 30%`, kendi tarafından içeri belirir (maske), alt şeritte rol ikonu + ad. Sıradaki yuva altın nabız, "seçiyor…". Kilitlenince kart kısa bir parlamayla dolar (`pick-in`; React anahtarı değişince animasyon yeniden oynar). |
| Ön izleme | `TeamColumn` `preview` | Sıra bendeyken havuzdan tıkladığım şampiyon onaylamadan kendi sıradaki yuvamda yarı saydam görünür (ban'da ban yuvasında). Sadece benim ekranımda; rakibe göstermek (LoL'deki hover) hub değişikliği ister, kullanıcı kararıyla ayrı adım. |
| Ban'lar | `.ban-slot` | Gri ikon + ince (2 px) tok kırmızı çapraz çizgi, köşelere değmez (her kenardan %18 içeride); düşerken mühür gibi basılır (`ban-in`). Boş yuva çizgili. İlk sürümde köşeden köşeye kalın neon bant vardı, kaba duruyordu (2026-11-23). |
| Ban anı | `BanFlash`, `latestBan` (`live/draft.ts`) | Kullanıcı isteği: ban düşünce 2 sn havuzun üstünde büyük sahne: splash renkli belirir (0-0,2 sn), griye döner ve kırmızı çizgi soldan sağa çekilir (0,5-0,9 sn), altta ad ve banlayan takım belirir (0,8-1,1 sn), söner (1,7-2 sn). İlk sürümdeki büyük eğik "BANLANDI" damgası kaba durduğu için kaldırıldı (2026-11-23; ekran okuyucuya gizli metin olarak kaldı). Tıklamayı engellemez (`pointer-events: none`). Zamanlayıcı yok: gösterilecek ban durumdan türetilir (ekran açıldığından beri gelen son ban); katman ban'ın adım numarasıyla anahtarlanır, her yeni ban'da yeniden takılır, CSS animasyonu bir kez oynayıp görünmez kalır. Ekran açıldığında görülen hamleler sayılmaz (rejoin'de eski ban'lar oynamaz); süre dolup boş geçen ban oynamaz (test). Durum iki oyuncuya aynı anda geldiği için ikisi de aynı anı görür. `DraftBoard` maç numarasıyla anahtarlanır (serinin yeni maçında sayaç sıfırdan). Hareket hassasiyetinde sadece belirip söner. |
| Havuz | `.pool-item`, `.role-filter` | Rol filtreleri oyunun pozisyon ikonlarıyla (CommunityDragon, altın renkli, temanın vurgu rengiyle aynı; `web/public/roles`, kullanıcı kararı). Üzerine gelince hafif büyüme + altın ışık; fearless kilidi 🔒 rozet; onay düğmesi ban'da kırmızı "Banla", pick'te "Kilitle". |
| İndirme | `web/scripts/fetch-champion-icons.mjs` | Splash'ler ve rol ikonları aynı komutla. Fiddlesticks'in centered splash'i sadece `FiddleSticks` adıyla var (`SPLASH_KEY` istisnası); ağ kopmasında (ECONNRESET) 3 kez yeniden dener. Splash'ler kaydedilmeden 640×360'a küçültülür (`sharp`, sadece geliştirme bağımlılığı; kullanıcı onaylı): tam boy 170 tane 18 MB, küçülmüş 3,8 MB (kart en fazla ~240×76, 2x ekranda 480 genişlik). Yama artık sabitlenebilir (`npm run icons -- 16.22.1`): Data Dragon 16.23.1'e geçmişti, en son yamayla çalıştırmak portreleri ve haritayı da değiştirirdi. Not: CommunityDragon'un 16.22 klasöründeki harita ikonları sonradan değişmiş; harita ikonları commit'teki halinde bırakıldı. |
| Erişilebilirlik, telefon | `index.css` | `prefers-reduced-motion`: animasyonlar kapanır. ≤ 760 px: takımlar üstte yan yana, havuz altta; ızgara sütunları `minmax(0, 1fr)` (içerik sütunu genişletmesin), ban ikonları 26 px. 375 px'te taşma yok (başsız Edge ile ölçüldü). |

Doğrulama: draft'ın iki anı (pick 1'de sıra mavide 14 sn; ban 1'de 3 sn) bileşenle çizilip başsız Edge'le ekran görüntüsü alındı (masaüstü 1200 px ve telefon 375 px); web 41 test + tsc + lint + build.

### 8.28 Uygulama: maç oynatıcısı, adım 1 (skor bandı, kadrolar, log kartları)

**Kavram:** oynatıcı turnuva yayını gibi okunsun: kim önde, kim ölü, ne oldu bir bakışta. Haritanın üstünde tek satırlık küçük HUD ve düz metin log vardı; kimin hangi şampiyon olduğu, kimin ölü olduğu ancak log okunarak anlaşılıyordu. Sunucu değişmedi; her şey var olan olaylardan ve dakika altın karelerinden, her karede T'den türetilir (geri sarma tutarlı). Kullanıcıyla üç adım: 1) skor bandı + kadrolar + log kartları (bu), 2) duyuru bandı + zaman çizelgesi, 3) karne + altın grafiği.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Veri | `web/src/match/scoreboard.ts` | Saf: `scoreboard(replay, state)` → şampiyon başına kill, ölüm, altın (dakika kareleri arasında doğrusal, HUD'daki takım farkıyla aynı yöntem), ölüyse doğmaya kalan sn; takım başına kill, altın, yıktığı kule, aldığı canavarlar (ejder, Herald, Baron, Elder; son savaş sayılmaz). Asist motorda olay değil: gösterilmez (K/Ö). |
| Skor bandı | `ScoreBand.tsx` `ScoreBand` | Takım adları, büyük kill skoru, saat; altında iki takımın kule/canavar sayıları (oyun ikonlarıyla; Herald ve Elder sadece alındıysa) ve ortadan önde olana doğru dolan altın çubuğu (yarım çubuk = 10.000 altın, 100'e yuvarlanmış fark). Draft bandıyla aynı görsel dil. |
| Kadrolar | `TeamRoster` | Haritanın iki yanında 5'er satır: portre, rol ikonu, ad, K/Ö, kısa altın ("8,2k"). Ölü: portre gri + üstünde doğma sayacı. Kırmızı ayna. Uzun ad "…" ile kısalır. |
| Log kartları | `EventLog.tsx` | Her olay bir kart: saat, ikon (kill'de öldüren ⚔ ölen portreleri; canavar, kule, nexus oyun ikonları; çatışma ⚔), metin. Takım rengi soldaki şeritte; yazı sadece büyük olaylarda takım renginde (ilk denemede bütün yazılar renkliydi, okunmuyordu). Kart anahtarı olayın belgedeki sırası: yeni kart kayarak gelir, eskiler yeniden çizilmez. Log artık haritanın altında (kadrolar yanlarda). |
| Canavar ikonları | `web/public/map/dragon.png`, `dragon_elder.png`, `riftherald.png`, `baron.png` | Kullanıcı kararı: emoji değil oyunun minimap ikonları (CommunityDragon, kule ikonlarıyla aynı klasör ve yama). Betikteki listeye eklendi; kule ikonları upstream'de değiştiği için betiğin tamamı çalıştırılmadı, dördü aynı adreslerden indirildi. |
| Yerleşim | `index.css` | Masaüstü: kadro 180 px · harita 600 · kadro 180. ≤ 980 px: kadrolar haritanın üstünde yan yana. ≤ 560 px: altın çubuğu kendi satırına iner (ikonlarla yan yana 31 px taşıyordu). 375 px'te taşma yok (başsız Edge ile ölçüldü). |
| Dosya adı | `ScoreBand.tsx` | Bileşen dosyası önce `Scoreboard.tsx`'ti: Windows'ta `scoreboard.ts` ile büyük/küçük harf çakışması (TS1149). |

Doğrulama: `scoreboard.test.ts` (kill/ölüm toplamı olaylarla, takım altın farkı HUD ile ±10, doğma sayacı, canavar ve kule sayıları, kısa altın); maçın 17. ve 22. dakikası bileşenlerle çizilip başsız Edge'le ekran görüntüsü alındı (1200, 760 ve 375 px); web 46 test + tsc + lint + build.

### 8.29 Uygulama: maç oynatıcısı, adım 2 (büyük an bandı, zaman çizelgesi)

**Kavram:** büyük anlar kaçmasın, maçta istenen ana gidilebilsin. İkisi de T'den (ve oynatma hızından) türetilir, zamanlayıcı yok: geri sarınca, atlayınca doğru.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Hangi anlar | `web/src/match/highlights.ts` `announcementAt` | İlk kan (log metni "İlk kan!" ile başlayan kill), ejder, Herald, Baron, Elder, ejder ruhu, throw, son takım savaşı, nexus. Sıradan kill, kule ve çatışma duyurulmaz (log'da ve çizelgede zaten var; her biri bant olsa bant hiç inmezdi). |
| Süre | `BANNER_SECONDS` | Bant ~2 gerçek saniye: pencere = 2 × 20 × hız oyun saniyesi (1x'te 40, 4x'te 160). Pencerede birden çok an varsa en yenisi. Bant olayın sırasıyla anahtarlanır, CSS animasyonu bir kez oynar ve görünmez kalır (ban anıyla aynı yöntem). "Sona atla" → "NEXUS DÜŞTÜ". |
| Bant | `AnnounceBanner.tsx` | Haritanın en üstünde (top koridor hizası): ilk denemede %14'teydi, Baron çukurundaki kavgayı örtüyordu. Oyun ikonu, takım renginde büyük başlık, altında log metni (ilk denemede "Mavi · Mavi Baron'u aldı" tekrar ediyordu; takım başlığın renginden okunur). Tıklamayı engellemez; hareket hassasiyetinde sadece belirip söner. |
| Zaman çizelgesi | `Scrubber.tsx`, `timelineMarkers` | Haritanın altında maçın tamamı: kill'ler takım renginde ince çizgi, canavar, kule ve nexus oyun ikonlarıyla (altında alan takımın rengi). Altında gerçek bir `input range` (görünmez iz, altın dikey tutamaç): fare, dokunma ve klavye; `aria-valuetext` saat. Atlamak bedava: konum (`poseAt`), skor, log hepsi T'den. Bitmiş maçta geri sarınca karne gizlenir, sona gelince yine açılır (izlendi bildirimi bir kez). |
| Dosya adları | | `Timeline.tsx` / `Highlights.tsx` olamazdı: Windows'ta `timeline.ts` / `highlights.ts` ile büyük/küçük harf çakışması (§8.28'deki gibi). |

Doğrulama: `highlights.test.ts` (ilk kan penceresi içinde var, dışında yok; sıradan kill duyurulmaz; ejder alan takımla; maç sonunda nexus; her kill/canavar/kule/nexus için 0-1 arası bir işaret). Baron anında (22:35) bant animasyonun 0,8. saniyesinde durdurulup başsız Edge'le ekran görüntüsü alındı (1200 ve 375 px; taşma yok). Web 50 test + tsc + lint + build.

### 8.30 Uygulama: maç oynatıcısı, adım 3 (karne)

**Kavram:** karne "neden kazandın?" sorusunu bir bakışta cevaplasın: sonuç, maçın akışı (altın kimdeydi, ne zaman döndü), sonra ayrıntı. İçerik aynı (§16.11), sunuş değişti; sunucu değişmedi.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kazanan bandı | `MatchReport.tsx` | Kazananın renginde büyük başlık ("Kazandın!" / "Kaybettin." / "Mavi kazandı"), dakika, bitiş türü, son savaşın ihtimali; altında maç sonu özeti (kill, altın, kule, ejder, Baron; `scoreboard` maç sonu durumuyla). |
| Altın farkı grafiği | `GoldChart.tsx` | Tek seri, iki yönlü: dakika başına mavi − kırmızı altın (`goldFrames`). Çizgi 2 px, alan seri renginde %14 tül; sıfırın üstü mavi, altı kırmızı (aynı yol iki kez çizilir, sıfır çizgisinden kırpılır). Tek eksen, üst sınır farkı kapsayan yuvarlak sayı (en az 1.000), ızgara saç teli (±sınır ve yarısı), eksen yazısı kısa ("+5k": dar ekranda büyüyen yazı sol boşluğa sığsın). Üstte canavar ve nexus anları oyun ikonlarıyla, çizim alanında alan takımın renginde ince çizgi. Tek seri: lejant yok, başlık ne çizildiğini ve yönü söyler. Renk: takım renkleri koyu zeminde (#181d26) dataviz doğrulayıcısından geçti (renk körlüğü ΔE 22,6, normal 29,4, kontrast ≥ 3:1). |
| İmleç | | Çizim alanının tamamı hedef: dikey çizgi en yakın dakikaya oturur, noktada yüzey renginde halka; kutuda fark (önde), kim önde, saat ve o dakikanın canavar anları. Dokunmatikte dokununca da açılır (`pointerdown`). Erişilebilirlik: "Tablo olarak göster" açılır kutusu (dakika, fark, önde). |
| Altın kaynakları | `GoldSources` | Düz tablo yerine karşılıklı çubuklar: değer, mavi yarı (ortaya yaslı), kalem, kırmızı yarı, değer; ölçek bütün kalemlerde ortak (kalemler birbiriyle de karşılaştırılır); en üstte toplam. Değerler yazıyla, renk sadece çubukta. |
| Kartlar | `.report-card`, `.report-list` | Draft kuralları aynı (etkiye göre çubuklar). Hiper taşıyıcılar ve rol dışı kumarlar portreli satırlar, takım renginde şerit. ≤ 760 px tek sütun. |

Doğrulama: render testi (kazandın/kaybettin/nötr, altın kaynakları, toplam, draft kuralları) geçiyor. Karne Vite'ta geçici bir sayfada gerçek React'le çizildi; grafiğe yapay fare hareketi gönderilip imleç kutusu görüldü (22. ve 14. dakika: "+3.055, Mavi önde · 14:00, Herald (Mavi)"); 1150 ve 500 px ekran görüntüleri (ilk denemede x eksenindeki "dk" 35 ile çakışıyordu, telefonda "+5.000" sol kenara sığmıyordu; ikisi düzeltildi). Web 50 test + tsc + lint + build.

### 8.31 Uygulama: tema, ana sayfa ve lobi

**Kavram:** ilk izlenim. Linke tıklayan arkadaş ne olduğunu bir bakışta anlasın; lobide kim nerede, skor kaç, sırada ne var hemen görünsün. Tema token'larla tek yerde değiştiği için bütün site (draft, oynatıcı, karne) aynı anda yeni görünüme geçti. Sunucu değişmedi.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Tema | `index.css` `:root` | Koyu lacivert zemin (`--bg #0a0c1d`, köşelerde iki hafif çivit/mor ışık lekesi), mor-lacivert paneller (`--panel #141735`, `--panel-2 #1c2047`), lavanta vurgu (`--accent #a78bfa`), ana düğme çivitten mora geçiş (`--accent-grad`). Takım renkleri (mavi/kırmızı) temadan bağımsız, aynı kaldı. Kontrast: takım mavisi/kırmızısı panelde 5,3 / 4,7:1, ikincil yazı 6,6:1. Eski altın vurgunun parıltıları (havuz, kilitle) yeni vurguya geçti; ban düğmesi beyaz yazı okunsun diye koyu kırmızı geçiş. |
| Renk dağılımı 45/45/10 (2026-11-23) | `index.css` `--pop*` | Lacivert (%45) ve mor (%45) zemin ve paneller; %10 şeftali (`--pop #ffab7a`, düğmede `--pop-grad` + koyu yazı `--pop-ink`) sadece "göz buraya" yerlerinde: ana düğmeler (`button.primary`, `a.button.primary`: Lobi aç, Hazırım, Linki kopyala, Kilitle, Yeni seri aç), seçili format kutusu, açık fearless düğmesi, Fearless rozeti (`.chip.accent`). Neden: vurgu da mor olunca zeminle aynı aileden kalıyor, öne çıkmıyordu; şeftali morun karşısındaki sıcak ton. Lavanta (`--accent`) kalanlarda sürüyor (odak halkası, linkler, süre çubuğu, çizelge, draft slot parıltısı), yoksa %10 aşılır. Adaylar (altın, şeftali, nane, limon) yan yana gösterildi, kullanıcı şeftaliyi seçti; kırmızı takıma yakınlığı bilinen risk (draft'ta pick düğmesi şeftali, ban düğmesi koyu kırmızı ve beyaz yazılı, ayrışıyor). |
| Üst şerit çubuksuz (2026-11-23) | `Layout.tsx`, `.top`, `--top-h` | Üstteki çubuğun dolgusu, alt çizgisi ve bulanıklığı kaldırıldı; logo aynı yerde (yükseklik `--top-h` 58 px = 14 + 30 logo + 14), zeminin üstünde durur. Ana sayfa görseli bu kadar yukarı uzar (`top: -24px - --top-h`, boy `440 px + --top-h`, telefonda `300 px + --top-h`), sayfanın tepesinden başlar; alt ucu yerinde. `.top` z-index 1: görsel logonun altında kalır. Bütün sayfalarda aynı (lobi, draft, maç: logo düz zeminde). |
| Yumuşak köşeler | `--radius` 16 px, `--radius-sm` 10 px | Kartlar ve büyük kutular (harita, draft başlığı, skor bandı, büyük an bandı, karne) `--radius`, düğme ve girdiler `--radius-sm`. Küçük portreler ve çubuklar olduğu gibi. |
| Yazı tipi | `@fontsource-variable/outfit`, `main.tsx` | Outfit (değişken ağırlık, latin + latin-ext: ş ğ ı İ var). Google Fonts'tan değil npm paketinden: Vite `/assets` altına hash'li koyar, gateway kendisi sunar. Neden: oyuncunun IP'si üçüncü tarafa gitmesin (portrelerdeki karar, §1). Değiştirmek: paket + `--font` tek satır. |
| Ana sayfa | `HomePage.tsx` | Solda karşılama (başlık, kısa anlatım, 4 adım: lobi aç → linki at → draft → izle), sağda lobi açma kartı: format büyük seçenek kutuları ("İlk 2 galibiyet"), fearless açma-kapama düğmesi, tam genişlik "Lobi aç". Kart sütunun altına yaslı (alt kenarı soldaki adımlarla aynı hizada); geniş ekranda sayfa içerik alanının sağına en fazla 160 px taşar (kart sağa kayar, aradaki boşlukta arka plan görünür), soluna en fazla 40 px (yazı ve adımlar biraz sola; 1180 px altında taşma yok); logo da sadece ana sayfada aynı formülle kayar, hizalı kalır (`.app:has(.home) .brand`; diğer sayfalarda logo içerik kenarında). Üst boşluk 64 px. Arka plan dönen kostüm splash'ları: 14 görsel (2026-11-23'te değişti), rastgele birinden başlar, 5 sn'de bir 1,2 sn'lik yumuşak geçiş (`HomeBackdrop.tsx`). Tembel yükleme: görünenler + sıradaki çizilir. Hareket azaltma tercihinde döngü yok. İlk 6 görsel (Spirit Blossom Ahri, K/DA ALL OUT Kai'Sa, Star Guardian Jinx, Elementalist Lux, Dark Star Thresh, Star Guardian Syndra) bulanık duruyordu. Sebep çözünürlük değil, 1280×720 her kaynakta (Data Dragon, CommunityDragon, oyun dosyaları) tavan. Sebep ressamın alan derinliği: karakter net, kenarlar bilerek bulanık; bizim şeritte de görünen yer tam kenarlar (yazının arkası, orta boşluk; sağı lobi kartı kapatır). Üstüne %6 yakınlaşma animasyonu görüntüyü yumuşatıyordu, kaldırıldı. Seçim: mor-mavi temalı serilerden 522 kostüm tarandı; görünen şeritte sol yarı ve ortanın keskinliği (Laplace varyansı) ve mor-mavi piksel oranı ölçüldü, en iyi 24'ten 14'ü gözle seçildi (eski Kai'Sa/Ahri sol yarı ~110-140, yeniler ~450-1800). Liste: Soul Fighter Evelynn, Winterblessed Sylas, Spirit Blossom Master Yi, Cosmic Paladins Nunu & Willump, Empyrean Malzahar, Snow Moon Varus, Inkshadow Lee Sin, Cosmic Blade Master Yi, Spirit Blossom Hwei, Cosmic Huntress Nidalee, Soul Fighter Gwen, Winterblessed Senna, Bewitching Syndra, Soul Fighter Jhin (mor ağırlıklı ve mavi ağırlıklı sırayla). Görsel düz (eğim yok), sinema şeridi gibi geniş; iki maske kesişir (yatay: iki yan söner, dikey: alt söner), kenarda sert çizgi kalmaz. İlk sürümde üç eğik (skewX) splash vardı, yamuk ve lekeli duruyordu. Görseller tam boy: `/champions/hero/{id}-{kostüm}.jpg` (1280×720, Riot'un dosyası yeniden sıkıştırılmadan, tanesi 110-175 KB, toplam ~1,9 MB ama tembel yüklenir); kart için küçültülmüş 640'lık splash geniş ekranda ~1100 px'e büyüyüp bulanıklaşıyordu. Liste `web/src/pages/backdrop.json` ({ id, skin, name }; kostüm numarası Data Dragon şampiyon belgesindeki `skins[].num`), sayfa ve indirme betiği ortak okur: `npm run icons -- 16.22.1 --hero` sadece bunları indirir (portrelere dokunmaz). Her kostümün ortalanmış (centered) splash'ı yok (PROJECT: Zed, K/DA ALL OUT Akali 403); betik bu durumda durur. Radyo ve onay kutusu görsel kartın içinde `sr-only`: klavyeyle odaklanır, odakta kartın çevresi parlar. ≤ 860 px tek sütun. |
| Davet sayfası | `LobbyPage.tsx` | Lobi kodu, "Seriye çağrıldın" / "Tekrar hoş geldin" (koltuk anahtarı varsa), tam genişlik düğme. Mantık aynı. |
| Seri bandı | `SeriesBand`, `SeatCard` | Solda A, ortada format/fearless rozetleri + büyük skor + "İlk N galibiyet seriyi alır" (`WINS_TO_TAKE`), sağda B (aynalı). Koltukta: Sen/Rakip/Boş koltuk, bağlantı noktası (yeşil/kırmızı, boşsa gri), hükmen sayacı, bu maçtaki renk (avatar çerçevesi + rozet; seri bitince yok). Draft ya da maç açıkken band incelir (`compact`), ekranı onlara bırakır. ≤ 560 px skor üstte, koltuklar altta yan yana. |
| Davet kartı | `Invite` | Nabız atan nokta + "Rakip bekleniyor", link kutusu, "Linki kopyala" → 2 sn "Kopyalandı ✓". Pano API'si yoksa (HTTPS dışı) ya da reddederse link seçilir, elle kopyalanır. |
| Seri paneli | `SeriesPanel` | Sıradaki maç kartı (bu maçtaki rengin hafif tülü, "Bu maçta mavisin", ilk ban/pick kimde, büyük "Hazırım", rakip hazırsa yeşil rozet). Maç listesi satır satır: renk rozeti, sonuç (Kazandın / Kaybettin / İzlenmedi), "Tekrar izle", paylaşım linki. Seri bitince sonuç kartı ve "Yeni seri aç". Lobi kapandı ekranında da aynı düğme. |

Doğrulama: Vite'ta geçici bir önizleme sayfası (hub ve şampiyon isteği sahte modülle) lobinin her hâlini çizdi: ana sayfa, davet, rakip bekleniyor, hazır, seri ortası (bo5 1-1, rakip kopuk, hükmen sayacı), draft (ince bant), seri bitti, maç oynatıcısı. Başsız Edge'le 1280 px ve 390 px (390'lık iframe içinde; başsız Edge'in en dar penceresi bundan geniş) ekran görüntüleri. İlk denemede splash kenarları sert, logo içerikten 16 px solda, hükmen sayacı draft saatinin büyük yazısını almış ve telefonda koltuk durum satırı parçalanıyordu; dördü düzeltildi. Web 50 test + tsc + lint + build.

### 8.32 Uygulama: draft'ta rakibin ön izlemesi (hover)

**Kavram:** Sırası gelen oyuncu havuzda bir şampiyona tıklayınca (henüz kilitlemeden) rakip de görür: o takımın parlayan boş yuvasında (ban ya da pick) şampiyon yarı saydam belirir. Gerçek LoL'de rakip hover'ı görmez; burası turnuva yayınının görünümü (izleyici görür). Blöfe de kapı açar: Ahri'ye tıkla, son saniyede Syndra'yı kilitle. Hamle değildir: durum, revizyon, kayıt değişmez.

**Akış (örnek: mavi 7. adımda Ahri'ye tıklıyor):** istemci `Preview("ahri")` → hub kimliği token'dan bilir, renk koltuktan (istemciden değil) → Domain hamleyle aynı kurallarla doğrular (faz, süre, sıra, havuz, alınmamış, fearless) ama hiçbir şeyi değiştirmez, adımın numarasını döner → hub `OthersInGroup` ile `OpponentPreview { side: "blue", step: 6, champion: "ahri" }` yollar (gönderen geri almaz, `LobbyUpdated` gitmez) → rakip istemci sadece adım hâlâ 6 ve sıra maviyse gösterir. Mavi kilitleyince adım 7 olur, eski ön izleme kendiliğinden düşer; ayrı "temizle" mesajı gerekmez. Seçim bırakılırsa `Preview(null)`.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Domain | `DraftSession.Preview`, `Lobby.Preview`, `DraftPreview` | Hamle ile ön izleme ortak iki kontrolden geçer: `CheckTurn` (adım açık, süre dolmadı, sıra bu takımda) ve `CheckChampion` (havuzda, alınmamış, fearless kilidi yok); `Act` bunlara bölündü, davranışı aynı. Ön izleme `Once`'tan geçmez: tekrar koruması yok, `Revision` ve `LastActivity` değişmez. Draft yoksa `phase_closed`, lobide değilse `not_in_lobby`. |
| Application | `LobbyCommands.Preview` | Lobinin kilidi altında okunur (aynı anda gelen hamleyle çelişmesin), token'daki koltuk kontrolü hamlelerle aynı. Kayıt ve yayın yok. |
| Hub | `DraftHub.Preview(string? champion)` | `actionId` yok: kaybolan ön izleme tekrar denenmez, sıradaki seçim yenisini yollar. Şampiyon kimliği hamlelerdeki gibi doğrulanır (`invalid_champion_id`). Cevap sadece gönderene (`HubResultDto`). |
| Mesaj limiti | `RateLimitHubFilter` | Ön izleme ayrı kovadan: saniyede 5, dakika kovası yok. Hamle bütçesini yemez (aynı kovayı paylaşsaydı hızlı tıklayan oyuncu kendi Pick'ini engelletir, ihtarla bağlantısını bile kaybedebilirdi). İhtar kuralı aynı (SISTEM §8.5). |
| İstemci, gönderme | `useLobbyConnection.preview`, `DraftBoard` | `connection.send` (ateşle ve unut, cevap beklenmez; bağlı değilse hiç gönderilmez). Seçim ya da adım değişince gider, en fazla 300 ms'de bir (saniyede en çok 4 < 5): zamanlayıcı her değişiklikte yeniden kurulur ama hedef an (son gönderim + 300 ms) sabit, hızlı tıklama gönderimi ertelemez; arada değişenlerden sadece sonuncusu gider. Adım bağımlılıkta: art arda iki adım aynı takımdaysa seçim yeni adımla yeniden gider. |
| İstemci, gösterme | `live/draft.ts` `opponentChoice`, `DraftBoard` | Son gelen `OpponentPreview` tutulur; gösterilir mi ekran karar verir: şampiyon var, kendi rengim değil (aynı oyuncunun başka sekmesi), sıra onda, adım aynı, şampiyon bu arada alınmamış. Sıradaki yuvada görünen tek kaynak `shown`: sıra bendeyse benim seçimim, değilse rakibinki. Görünüm kendi ön izlememle aynı (`active preview`). |

Doğrulama: Domain 9 yeni test (ban ve pick adımında adım numarası, durum değişmez ve ön izlenen hâlâ ban'lanabilir, null ile temizleme, sırası olmayan, alınmış/havuz dışı/fearless kilitli, süresi dolmuş ve swap, lobide renk koltuktan ve revizyon artmaz, lobide olmayan ve draft öncesi; toplam 119). API 4 yeni test (rakibe gider, gönderene ve `LobbyUpdated` olarak gitmez; null ile temizleme; sırası olmayanınki reddedilir ve gitmez; ön izleme kovası hamle bütçesini yemez; toplam 96). Web 1 yeni test (`opponentChoice`; toplam 51) + tsc + lint. Uçtan uca: API + gateway yerelde (geçici sırlarla), iki oyuncu gateway üzerinden gerçek WebSocket'le: mavinin ön izlemesini kırmızı gördü (adım 0), gönderen almadı, `LobbyUpdated` gitmedi; kırmızınınki `not_your_turn`; 300 ms aralıkla 10 ön izleme hiç takılmadı; beklemeden 8 ön izlemenin 6'sı `rate_limited` ama hemen ardından Ban geçti, bağlantı açık kaldı; sıra geçince kırmızının ön izlemesini mavi gördü (adım 1). Arayüzde rakibin ön izlemesi tarayıcıda gözle denenmedi (görünüm kendi ön izlemeyle aynı sınıf).

### 8.33 Uygulama: "Ban yok" ve boş ban görünümü

**Sorun (kullanıcı, 2026-11-23):** AFK kalınca ban'lar atılmamış ama şampiyonlar seçilmiş görünüyordu. Kural doğruydu: süresi dolan ban adımı boş geçer, 6 ban adımı bitince pick turu başlar, pick'te süre dolunca rastgele şampiyon seçilir (DESIGN §2). Hata ekrandaydı: şampiyonsuz (boş) ban, oynanmamış yuvayla aynı çiziliyordu (yuva "dolu" sayılırken şampiyona bakılıyordu). Şeritte her takımda "1 ban + 4 boş yuva" görünüp ban turu bitmemiş gibi duruyordu.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Boş ban görünümü | `live/draft.ts` `banSlots`, `DraftBoard` `BanRow`, `NoBanIcon` | Ban yuvasının üç hâli: banlandı (gri ikon + ince çizgi), boş geçti (⊘, "Ban yok" ipucu), henüz sırası gelmedi (çizgili zemin). Boş geçen "oynanmış" sayılır; sıradaki yuva = oynanmışların sayısı. Ban anı (`BanFlash`) boş ban'da yine oynamaz. |
| "Ban yok" hamlesi | `DraftSession.SkipBan`, `Lobby.SkipBan`, `LobbyCommands.SkipBan`, `DraftHub.SkipBan(actionId)` | LoL'deki None. Sadece ban adımında (`wrong_action`) ve sıra sendeyken; süre ve sıra kontrolü hamlelerle ortak (`CheckTurn`). Sonucu zaman aşımıyla aynı: şampiyonsuz ban, ama `byTimeout: false` (kayıtta bilerek geçildiği belli). Normal hamle: `actionId` ile tekrar koruması, mesaj limitinde hamle kovası. |
| Arayüz | `DraftBoard` | Ban adımında havuzun ilk kutusu "Ban yok" (filtre ve aramadan bağımsız); seç, sonra "Onayla: Ban yok" (tek tıkla geçilmesin). Seçim değeri `-` (şampiyon kimliği olamaz); pick adımına geçilince düşer. Seçiliyken rakibe ön izleme gitmez (yuva boş görünür). |

Doğrulama: Domain 4 yeni test (ban adımında boş ban yazılır, sıra ilerler, sayaç yenilenir, `byTimeout` false; pick adımında `wrong_action`; sırası olmayan ve süresi dolan reddedilir; 6 adım "Ban yok" sonrası faz Pick1; toplam 123). API 1 yeni test (boş ban rakibe yayınlanır; toplam 97). Web 1 yeni test (`banSlots`: banlandı / boş geçti / oynanmadı; toplam 52) + tsc + lint. Uçtan uca gateway üzerinden: sırası olmayanınki `not_your_turn`; mavinin "Ban yok"unu kırmızı şampiyonsuz ve `byTimeout: false` gördü; 6 ban adımı "Ban yok"la geçilince faz `pick1`; pick adımında `wrong_action`. Görünüm gerçek CSS'le ayrı sayfada çizilip gözle kontrol edildi (⊘ yuvalar, "Ban yok" kutusu seçili).

### 8.34 Uygulama: savaş dizilişi, ormancının programı, gank zamanı ve ormancı istilası

**Sorun (kullanıcı, 2026-11-24):** ejderde 5 kişi üst üste biniyordu, savaşta dağılmıyorlardı. İki ormancı birbirinin kopyası gibi hareket ediyordu: aynı saniyelerde aynı sıradaki kampları alıyorlardı (`CAMPS[side][floor(t / 18) % 4]`), baskınları da aynıydı (gank hep 2:40, 5:40, 8:40…). Ormancı istilası (oyun planının adayı, §4.10) için hem motor hem ön yüz lazımdı.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Savaş dizilişi | `nav.ts` `formation`, `positions.ts` `formationSpot`/`axisOf`/`assign` | Objektif, son savaş, kuşatma, nehir çatışması ve istila aynı dizilişi kullanır: her takım merkezin kendi yanında, ön sıra (top, ormancı, support) 28 birim, arka sıra (mid, adc) 56 birim; savaş anında (olayın saniyesinden sonra) ön sıra 13'e, arka 40'a girer. Yerler yürünebilir alana yerleşir: merkezden yürüyerek 110 birimde ulaşılan, duvara ≥ 2 hücre uzak hücreler; her yer öncekilerden ≥ 26 (ikon çapı) uzak, yer yoksa aralık daralır. Eksen merkez başına bir kez seçilir: mavi üsse bakan 8 yönden istenen yerlere toplam kayması en az olan (ejder çukurunun mavi yanı duvar: takımlar nehir boyunca karşılaşır; açık alanda çapraz). Yerler önce bulunur, takıma sonra dağıtılır (eksende maviye en yakın 5'i mavi, cepheye en yakın 3'ü ön sıra): duvar yüzünden takımlar karışmaz. Merkez + evre başına önbellek. |
| Olay meşguliyeti tek yerde | `engagement.ts` | "Şu an hangi olayla meşgul" (savaş, gank, split, istila, recall) sadece olay listesinden; konum katmanı noktaya çevirir, ormancının programı "meşgul mü"yu sorar. İki katman aynı pencereleri görür. `deadAt`: kill olaylarından ölü mü (`stateAt` ile aynı kural). |
| Recall | `engagement.ts` | İlk recall 6:00-10:30 (eskiden 1:30'dan: minyon gelmeden dönen koridorcu, ilk turunun ortasında dönen ormancı). Pencerenin başından 14 + 45 sn içinde objektif ya da kuşatma varsa o recall atlanır (yeni test yakaladı: Draven ejderden 34 sn önce recall'dan koşuyordu). |
| Ormancının programı | `jungle.ts`, `geometry.ts` `JUNGLE` | 6 kamp gerçek koordinatta (kırmızı taraf merkeze göre ayna). Kamplar 1:30'da doğar, küçükler 2:15, buff'lar 5:00 sonra yeniden. İlk tur sabit rota (üstten: mavi buff → gromp → kurtlar → kuşlar → kırmızı → kurbağa, ya da alttan tersi), sonra en erken bitirebileceği kamp. Meşgulken kamp temizlenmez. Yengeç doğmadan (3:30) boşta kalan sıradaki kampta bekler; sonra 14. dk'ya kadar kendi tarafında nehre (yengeç), sonra mid'e yakın dolaşır. Başlangıç tarafı ve temizleme hızı (±%15) şampiyon + taraftan (FNV özeti): iki ormancı farklı akar. Maç başına bir kez (olay listesi başına önbellek), saf. |
| Gank zamanı | `MatchRun.Jungle.cs` | Pencereler (dk 4, 6-7, 9-10, 12-13, 17-18, 23-24), dakika ve 10-55. saniye pencerenin başında zarla (çatışma pencereleriyle aynı yöntem). Objektifli dakikada aynı zar 50-55'e sıkışır (ormancı 14 sn önce çıkar; objektif savaşı 30-35. sn). Zar sırası değişti: denge yeniden ölçüldü (DENGE.md). |
| Boş takımla savaş (eski hata) | `MatchRun.Objectives.cs` `FightProbability` | Bir tarafta savaşacak kimse yoksa kurallar hesaplanmaz, diğer taraf %90. Eskiden savunanın beşi de ölüyken kuşatmada K11 boş listenin ortalamasını alıp motor çöküyordu (canlıda maç simüle edilemezdi); yeni zar sırasıyla test maçlarında ortaya çıktı. Regresyon testi: 3.000 seed × 3 draft çökmeden biter. |
| Ormancı istilası | `MatchRun.Invade.cs`, `InvadeEvent`, `JungleCamp` | DESIGN §4.5. Ayrı altın kaynağı yok: çalınan kamp `AddFarm` (4 CS), "ormancı geride" orman akışına ±1 tempo 3 dk (`InvadeTempoAt`; farm dilimleri altına çevirir), kill'ler kill kurallarından. Zar sırası dk 5'in başında (var mı, saniye), çözümde: taraf, kamp, yardımcılar, cevap, kazanan, kill sayısı. Dengeli'de zar yalnızca dk 5'te: diğer akışlar etkilenmez. |
| Sözleşme | `MatchReplay.cs` | Yeni olay `invade` (side, camp, invaders, defenders, stolen, probability, lead, tail). Ekleme: eski kayıtlar değişmez, sürüm 1 kalır. |
| İstilanın ön yüzü | `types.ts` `winnerSide`, `engagement.ts`, `EventLog`, `highlights.ts`, `MapView` | Katılanlar rakibin kampına yürür (savaş dizilişi, lead 16 sn). Log kartı istilacı ormancının portresiyle, büyük olay; bant "ORMAN İSTİLASI" / "İSTİLA PÜSKÜRTÜLDÜ"; haritada "İstila" / "Püskürtüldü" işareti. Renk kazananın: püskürtülen istilada savunan (`winnerSide`). |

Doğrulama: Motor 194 test (yeni: gank pencereleri ve dağılımı, objektif sonrası gank, istila 5 test: sıklık %15-25, cevapsız/cevaplı, katılanlar, çalınan kampın CS farkı; çökme regresyonu). İki istatistik testi düzeltildi: rol dışı oynaklık eşiği 1,2 → 1,12 (gerçek oran 4.000 maçta 1,199: eşik tam ortalamadaydı, zar sırasına göre tutuyordu); ezici draft'ın 14. dk'da takım altınında önde olması "her maçta" → "%98'den fazla" (300 maçın 2'sinde shutdown'larla geri dönüş, tasarımın istediği). API 97, Domain 123, Gateway 51. Web 59 test (yeni: üst üste binme yok, takımlar kendi yanında, olay anında diziliş yerinde, orman programı 4 test, istila hareketi, istila bandının rengi) + tsc + lint. Görsel kontrol: dizilişler (ejder, Baron, son savaş, nehir, kuşatma) ve gerçek motordan istilalı bir maçın orman rotaları, istila anı, ejder dizilişi harita görseli üstüne çizilip gözle bakıldı. Denge: 60.000 draft, aynı ölçüm eski motorla da koşturulup şampiyon şampiyon karşılaştırıldı (DENGE.md).

### 8.35 Uygulama: oyun planı (F1)

**Hedef (DESIGN §4.10, kullanıcıyla 2026-11-24):** oyuncunun maça etkisi draft'la bitmesin. Swap'tan sonra 20 sn: iki oyuncu gizlice bir plan seçer, motor o takımın düğmelerini çevirir. Rakibin planı maç sonunda karnede.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Plan ve uyum (motor) | `GamePlan`, `PlanFit` (public), `Simulation/Tactics.cs` (`PlanKnobs`, `TeamTactics`, `PlanFits`), `MatchInput(…, bluePlan, redPlan)`, `MatchEngine.PlanFit` | Düğmeler tek tabloda (kod, veri dosyası değil: neredeyse her plan yeni düğme kodu ister). Kazanç uyumla (×1,25 / ×1 / ×0,75), bedel ters (×0,75 / ×1 / ×1,25). Düğmeler motorun ilgili yerlerinde: güç çarpanı (`EffectivePower`), koridor akışı (`LaneShift`), ek gank pencereleri ve bot tercihi (`ScheduleGank`, `PlayGank`), çatışma, objektif/Herald/kuşatma `d`'si (`PlanFightBonus`), split (tag, cevap, düello), kuşatma (eşik, bekleme, throw), istila (kesin, `d`, tempo). |
| Dengeli bit bit aynı | `BalancedPlanFingerprintTests` | Plan kodundan önce 400 maçın (Match/Even/Stomp/Split × 100 seed) olay, sonuç ve dakika karelerinin SHA-256'sı alındı; plansız maç bununla aynı kalmalı. Her düğme sıfırsa eklenmez, plan yoksa ek zar yok. |
| Plan testleri | `GamePlanTests` | Uyum ölçütleri (iki prototip takımı), plan verilmezse Dengeli, 49 plan çifti çökmeden, her planın etkisi planlı/plansız aynı seed'lerle: ek gank dk 8/11, bot'a gank ~%73, ejder payı artar Herald azalır, split daha az cevaplanır daha çok kule getirir, kuşatma daha erken ve sık, istila kesin ve o takımdan. |
| Denge aracı | `tools/LolDraft.Balance` `--plans`, `PlanBalance.cs` | Her draft rastgele plan çiftiyle ayna; plan zarları ayrı üreteçte (draft dizisi normal ölçümle aynı). Rapor: bütün planlara karşı, Dengeli'ye karşı uyan/nötr/uymayan, uyum dağılımı, 7×7 matris. Üç tur (DENGE.md). |
| Plan fazı (Domain) | `DraftPhase.Plan`, `MatchPlan`, `DraftSession.ChoosePlan`, `Lobby.ChoosePlan`, `DraftTimings.Plan` (20 sn), `DraftResult.BluePlan/RedPlan` | Swap kilitleri (ya da swap süresi) plan fazını açar; iki takım seçince ya da süre dolunca draft biter (seçmeyen Dengeli). Seçim tek seferlik (`plan_chosen`), geçersiz plan `invalid_plan`. Domain motoru bilmez: kendi `MatchPlan`'ı, Application çevirir. |
| Gizlilik | `DraftView` | Durumda sadece `bluePlanChosen`/`redPlanChosen`; plan `DraftResult`'ta ve replay'de. Kendi seçimini istemci hatırlar (sunucu kendine de söylemez; sayfa yenilenirse "planını seçtin"). Uyum gizli değil (dizilim herkese açık): plan fazında `bluePlanFits`/`redPlanFits`. |
| Application | `PlanAdvisor` (dizilim → motor takımı, uyum, plan çevirisi), `PlanNames` (sözleşme adları), `LobbyCommands.ChoosePlan`, `PlayMatch` (planlar motora, `MatchPlans` replay'e) | `LobbyView.Of(lobby, now, plans)`: uyum motordan, tek kaynak. Replay'e `plans: { blue: { plan, fit }, red: … }` eklendi (ekleme, sürüm 1 kalır; eski kayıtlarda yok). |
| Hub | `DraftHub.ChoosePlan(plan, actionId)` | Adlar: `balanced`, `dragonLate`, `earlyPressure`, `botPressure`, `split`, `fastFinish`, `invade`. Mesaj limitinde hamle kovası. |
| Ekran | `screens/PlanBoard.tsx`, `live/plans.ts`, `MatchReport` | 7 kart (ad, + kazanç, − bedel, kendi draft'ına göre uyum rozeti: uyumlu yeşil, nötr gri, uymuyor kırmızı). Kart seç, sonra "Planı kilitle" (tek tıkla seçilmesin); kilitlenen kart şeftali. Rakip: "seçiyor… / seçti ✓". Karnede iki takımın planı ve uyumu. |
| Geliştirme rakibi | `scripts/rakip.mjs` | Plan fazında uyumlu planlardan biri, yoksa rastgele. |

Doğrulama: Motor 217 (yeni: parmak izi, `GamePlanTests` 22), Domain 129 (yeni `DraftPlanTests` 6; dört test plan fazından geçecek şekilde), API 97 (hub testi plan fazı, gizlilik, `invalid_plan`, replay'de planlar; lobi saati testi swap → plan → maç), Gateway 51. Web 61 (+2 plan yardımcıları) + tsc + lint. Uçtan uca gateway üzerinden: iki geliştirme rakibi bo1'i ban → pick → swap → plan → maç akışıyla bitirdi (Hızlı bitir uyumlu / Erken baskı nötr), replay `GET /api/matches/{id}` iki takımın planını ve uyumunu taşıyor. Plan ekranı tarayıcıda gözle kontrol edilmedi (kullanıcı bakacak).

### 8.36 Uygulama: takım adı, kutusuz seri bandı, ekrana sığan harita

**İstek (kullanıcı, 2026-11-24):** Seri bandındaki dikdörtgen ve A/B kutuları "yapay zekâ işi" duruyordu; yerine oyuncunun koyduğu takım adı. BO3 rozeti Fearless gibi şeftali. Maç ekranında harita aşağı kaydırmadan tamamen görünmüyordu (1080p, tarayıcı yakınlaştırmalı).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Takım adı (Domain) | `TeamName`, `Lobby.NameOf`, `LobbyErrors.InvalidTeamName` | İsteğe bağlı değer nesnesi: NFC, baş/son boşluk kırpılır, aradaki boşluk teke iner; 2-16 karakter; sadece harf (tüm diller), rakam, boşluk, `. - _ '`. Görünmez ve yön değiştiren karakterler (Cc/Cf: U+202E, U+200B, satır sonu) ve emoji harf olmadığı için dışarıda; rakibin ekranına çizilen metin olduğu için katı (§8.6). Ad koltukla birlikte oturmada verilir, sonra değişmez. Vermeyen adsız. |
| Takım adı (API) | `POST /api/lobbies` `{ name }`, `POST .../join` `{ name }`, `SeatDto.name` | Boş ya da sadece boşluk = ad yok. Kurala uymayan `400 invalid_team_name`, koltuk alınmaz. Katılmada gövde isteğe bağlı ve sadece JSON başlığıyla okunur: gövdesiz ya da form başlıklı eski istek (geliştirme rakibi) adsız oturur, 415 almaz; bozuk JSON `400 invalid_body`. |
| Takım adı (istemci) | `TeamNameField`, `HomePage`, `LobbyPage`, `session.ts` `loadTeamName` | Lobi açma ve katılma formlarında; son kullanılan ad `localStorage`'da (sır değil, kolaylık). Bant ve maç skor bandı adı yazar; ad yoksa bantta "Sen"/"Rakip", skor bandında "Mavi"/"Kırmızı". Paylaşım sayfası (`/m/{id}`) ad bilmez (replay'e yazılmadı: herkese açık linkte kullanıcı metni 180 gün durmasın). |
| Seri bandı | `LobbyScreen` `SeatCard`, `index.css` `.series-band` | Kutu, gölge ve A/B kareleri yok; altta ortadan solan ince çizgi. Takımın bu maçtaki rengi adın dış kenarındaki 4 px'lik parlayan şeritte (boş koltukta kesik). Alt satır sadece gerektiğinde: bağlantı noktası, ad varsa "Sen"/"Rakip", koptuysa "Bağlı değil · hükmen N sn". BO3/BO5/BO1 rozeti `chip accent`. |
| Ekrana sığan harita | `MatchPlayer`, `GameViewer`, `index.css` `.player` | Harita kare: kenarı `clamp(320px, 100dvh − --player-chrome, 680px)`; `--player-chrome` (330 px) haritanın üstü ve altındaki her şeyin toplamı (üst şerit, seri bandı, skor bandı, zaman çizelgesi, düğmeler). Yer açmak için oynatıcının kartı ve "Maç N / Kapat" başlık satırı kalktı; "Kapat" düğme satırının sonunda. Kadrolar haritanın yanında dikeyde ortalı. 980 px altı eskisi gibi (kadrolar üstte, harita tam genişlik). |

Doğrulama: Domain 1 yeni test dosyası (`TeamNameTests`: kabul edilen ve temizlenen adlar, NFC eşitliği, 10 reddedilen biçim, lobi adı koltukta tutar; toplam 146). API 4 yeni test (adlar koltuklarda / vermeyen adsız, kurala uymayan ad 400 ve koltuk alınmaz, gövdesiz-form katılma adsız oturur, bozuk JSON 400; toplam 104). Web tsc + lint + 61 test. Uçtan uca gateway üzerinden: "  Kuzey   Kurtları " → "Kuzey Kurtları", "T1" koltuk B'de; `<b>` 400; form başlıklı gövdesiz katılma 200.

### 8.37 Uygulama: tek bant (draft ve maç) ve ekrana sığan draft

**İstek (kullanıcı, 2026-11-24):** Draft ve maç ekranında üstte seri bandı, altında da ekranın kendi mavi-kırmızı bandı vardı: takım adları iki kez yazılıyor, büyük yer kaplıyordu. Ban/pick ekranı da masaüstünde aşağı kaydırmadan sığmıyordu.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Tek bant | `LobbyScreen` (`ownBand`, `seriesHeader`, `SeatPresence`), `live/seriesHeader.ts`, `components/SeriesHeader.tsx` | Ban/pick ve maç izlerken seri bandı çizilmez; bilgisi o ekranın bandına `SeriesHeader` olarak geçer: renk → koltuk eşlemesiyle takım adı, görünür seri skoru (izlenmemiş maç sayılmaz), bağlantı. Swap ve plan fazında kendi bandı olmadığı için seri bandı ince hâliyle kalır; maçlar arası lobide tam hâli. |
| Draft bandı | `DraftBoard` `draft-head` | Her yanda takım adı + seri noktaları; altında bağlantı noktası ve "Sen" hapı. Ortada BO/Fearless rozetleri faz yazısının yanında, "Sıra <takım adı>: BAN" ve süre. Adsız takımda renk adı. |
| Maç bandı | `ScoreBand` | Aynı düzen: takım adı + noktalar, altında bağlantı ve "Sen"; rozetler saatin altında. Altın çubuğu önde olanın adını yazar. Paylaşım sayfasında seri bilgisi yok, renk adları. |
| Seri noktaları | `SeriesPips` | Espor yayınındaki gibi: seriyi almak için gereken kadar nokta (bo3 → 2, bo5 → 3), kazanılan kadarı takım renginde dolu. Bo1'de yok. Skor sayısı yerine nokta: bandı büyütmeden okunur. |
| Bağlantı | `SeatPresence` (`.presence`) | Nokta (yeşil/kırmızı); koptuysa yanında kırmızı "Bağlı değil · hükmen N sn". Seri bandı ve tek bant aynı parçayı kullanır (hükmen kuralı tek yerde). |
| Draft ekrana sığar | `index.css` `.draft` (≥ 761 px) | Alt bölüm yüksekliği `clamp(340px, 100dvh − 265px, 600px)`; 5 pick kartı bunu paylaşır (en fazla 96 px), havuz aynı yükseklikte, ızgara kendi içinde kayar. 760 px altı eskisi gibi (sayfa kayar). Maç ekranında seri bandı kalktığı için `--player-chrome` 330 → 290 (harita büyüdü). |

Doğrulama: Web 1 yeni test dosyası (`seriesHeader.test.ts`: ad / renk adı / seri bilgisi yok; toplam 63) + tsc + oxlint (uyarısız) + production build. Sunucu değişmedi.

### 8.38 Uygulama: yayın tabelası ve kadro şeritleri

**İstek (kullanıcı, 2026-11-24):** Maç ekranının üst bandı tek büyük dikdörtgende "yapay zekâ işi" duruyordu; parçalara ayrılmış, daha özgün bir tasarım. Kadro kartları da değişsin.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Tabela | `ScoreBand` (`.hud`, `.hud-team`, `.hud-center`) | LoL yayınlarının üst tabelası gibi, birbirine geçen üç parça. İki takım plakasının iç kenarı `--cut` (22 px) kadar çapraz kesik, ortadaki saat parçası ters yamuk; kesikler paralel. Orta parça iki yana `--cut − --seam` kadar taşar (negatif kenar boşluğu), böylece aralarında her yükseklikte `--seam` (6 px) boşluk kalır. Köşeler düz: yumuşak kart değil, yayın grafiği. Gölge üç parçanın toplamına (`filter: drop-shadow`; `box-shadow` `clip-path`'le kesilirdi). |
| Takım plakası | `.hud-team` | Takım rengi dış kenardan içeri solar, üst kenarda 3 px takım rengi çizgi. Ad + seri noktaları, altında bağlantı ve "Sen", altında kule/canavar sayıları; kill sayısı (2,6 rem) iç uçta, ortaya yakın. Kırmızı ayna. |
| Orta parça | `.hud-center` | En koyu zemin (`#0b0d22`, plakalardan ayrışsın): saat (1,7 rem), altında 6 px'lik ince altın çubuğu, önde olanın adıyla fark, BO/Fearless rozetleri. |
| Kadro | `.roster li` | Çerçeveli kart yerine yayın şeridi: dış kenarda 3 px takım rengi, içeri solan zemin, iç ucu tabeladaki gibi 10 px çapraz kesik. Ölünce zemin söner. |
| Telefon (≤ 560 px) | `index.css` | Orta parça üstte tam genişlik ve düz, iki plaka altında yan yana, kesikler 12 px. |

Doğrulama: tsc + oxlint + 63 web testi + production build. Görünüm headless Chrome'la kayıtlı bir maçın paylaşım sayfasında 1536×730 ve 420×900'de çekilip gözle kontrol edildi (kesikler paralel, boşluk eşit). Telefonda sayfanın sağa taşması bu değişiklikten önce de var (eski hâlin görüntüsüyle karşılaştırıldı); ayrı iş.

**Düzeltme (kullanıcı, 2026-11-24):** Plaka ve şeritlerin zeminine yayılan mavi/kırmızı garip duruyordu. Tek tarafa (sadece "sen") şeftali de dengesiz olurdu. Karar: iki tarafta da aynı nötr zemin (`--panel-2` → `--panel`), çerçeve çizgisi iki tarafta da şeftali (plakada üst çizgi `--pop-grad`, kadroda dış kenar `--pop`). Takım rengi sadece yazıda kalıyor: ad, kill sayısı, seri noktaları, K/D. Ölen şampiyonun şeridinde çizgi söner. Reddedildi: tamamen şeftali (takımlar ayırt edilemezdi, haritadaki mavi/kırmızıyla bağ kopardı).

### 8.39 Uygulama: oynatıcı sadeleşmesi (tasarım turu)

**Kavram:** Maç izleyen biri üç şey merak eder: kim önde, az önce ne oldu, nerede oluyor. Her öğe bu sorulardan birine cevap mı diye elendi; sonra hiyerarşi, gruplama, hizalama ve renk = anlam kuralına bakıldı (kullanıcıyla birlikte, 2026-11-24).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kontroller yok | `MatchPlayer` | Duraklat, hız (1x/2x/4x), "Sona atla" ve "Baştan izle" kalktı (kullanıcı). Maç hep 1x akar, bitince durur; zaman çizelgesinde geri sarılınca kendiliğinden yeniden akar (döngü `state.finished`'a bağlı). "Kapat" çizelgenin sağında; "Matematiği göster" sayfanın altındaki tam olay listesinin başında. Karne artık tam listenin üstünde. |
| Son olaylar şeridi | `MatchPlayer` `ticker`, `.ticker` | "Az önce ne oldu?" ekranda yoktu (log aşağıdaydı). Haritanın altında, harita genişliğinde 3 satır: en yenisi altta kayarak gelir, eskiler soluklaşır, uzun metin "…" ile kısalır, yükseklik sabit. Haritanın üstüne konmadı: alt kenarda bot koridoru ve üs var, savaşı örterdi. `contain: inline-size`: uzun metin harita sütununu genişletmez. |
| Izgara | `.player-main` | Kadrolar dikeyde ortalı ve havadaydı. Artık haritanın tam boyunda: 5 satır yüksekliği eşit paylaşır, üst ve alt kenarlar haritayla hizalı. Alanlar `'blue map red' / '. ticker .'`; 980 px altı kadrolar üstte yan yana. `--player-chrome` 290 → 320 (şerit eklendi, düğme satırı kalktı). |
| Renk = anlam | `.roster li` | 12 şeftali çizgi vardı; şeftali "göz buraya" anlamını yitirmişti. Şeftali sadece tabelanın üst çizgisinde; kadro kenarı sönük (`--line`). |
| Tabela sadeleşti | `ScoreBand`, `SeatPresence quiet` | Bağlantı noktası sadece koparsa görünür (bağlıyken yeşil nokta bilgi taşımıyordu); "Sen" adın yanında, ayrı satır yok. Altın farkı önde olan takımın kill sayısının altında ("+3,4k"); ortada saat, çubuk, rozetler. Draft bandında da aynı ("Sen" adın yanında, bağlantı sadece koparsa). |
| Yazı ölçeği | `index.css` `.hud-*` | 6 boy → 4: kill 2,4 rem, saat 1,5, takım adı 1,1, geri kalan küçük (0,9 sayılar, ~0,75 yardımcı). |

Doğrulama: tsc + oxlint + 63 web testi + production build. Headless Chrome'la 1536×730 ve 980×900'de çekilip bakıldı (kadrolar harita boyunda ve hizalı, tabela sade, orta genişlikte kadrolar üstte). Headless'ta animasyon akmadığı için olay şeridinin dolu hâli görülmedi (saat 00:00); kullanıcının gözünde.

### 8.40 Uygulama: altın ikonu, kill etiketi, kadro sütunları

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Altın ikonu | `components/CoinIcon.tsx`, `.gold-amount` | Kendi çizdiğimiz halkalı daire beğenilmedi (haritadaki inhibitöre de benziyordu). Yerine Lucide "coins" (iki üst üste madeni para; lucide-static 1.79.0, ISC lisansı, kaynak ve telif dosyanın başında). Satır içi SVG, renk ve boy yanındaki yazıdan (`currentColor`, 1.1em); renksiz bilerek (kadroda 10 kez tekrar eder). Kadroda `◎ 12,7k`, tabelada `+◎ 3,4k`; üstüne gelince tam miktar. |
| Kill etiketi | `ScoreBand` `.hud-score-label` | Büyük sayının üstünde küçük "Kill". Kullanıcı "K/D" önerdi; takım sayısı sadece kill olduğu için (ölüm = rakibin kill'i) "Kill" yazıldı. |
| Kill hizası | `.hud-gold.placeholder` | Altın farkı sadece öndekinde görünür; geride olan tarafta satır görünmez ama yer kaplar, iki kill sayısı aynı yükseklikte kalır. |
| Kadro sütunları | `.roster-stats` | K/D ve altın iki sabit sütun: K/D 4,5ch ("10/12" sığar, rakamlar eşit genişlikte), altın 5 satırda da aynı x'ten başlar. Kırmızı ayna: altın solda, K/D sağda, sağa yaslı. |

Doğrulama: tsc + oxlint + 63 web testi + build; headless Chrome 2× çözünürlükle bakıldı (sütunlar ve iki kill sayısı hizalı).

### 8.41 Uygulama: draft tabelası (maçla aynı dil)

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Parçalar | `DraftBoard` (`.hud.draft-hud`, `.draft-plate`, `.draft-center`) | Eski dikdörtgen bant + altındaki ayrı ban kutusu yerine maç tabelasının parçaları: iki çapraz kesik takım plakası (nötr zemin, şeftali üst çizgi) ve ortada ters yamuk koyu saat parçası. `.hud` kuralları ortak; draft plakası tek sütun iki satır (kill sütunu yok). |
| Ban'lar plakada | `BanRow` (`BanStrip` kalktı) | Her takımın 5 ban'ı kendi adının altında (gruplama: takımın ne yaptığı takımın yanında). Ayrı ban kutusu kalktığı için bant ~30 px kısaldı: `--draft-chrome` 265 → 240, pick kartları ve havuz büyüdü. Sıradaki yuva parlar, ön izleme orada; kırmızı ayna. |
| Orta parça | `.draft-center` | Üstte BO/Fearless + faz, ortada büyük süre (2,4 rem, son 5 sn kırmızı nabız), altında sıradakinin renginde ince süre çubuğu ve "Sıra sende: BAN". |
| Sıra | `.draft-plate.active` | Sırası olmayan takımın adı soluk, sıradakininki tam ve hafif parlar (önceki davranış). |
| Telefon (≤ 760 px) | `index.css` | Orta parça üstte tam genişlik ve düz, iki plaka altında yan yana; ban yuvaları 28 px. |

Doğrulama: tsc + oxlint + 63 web testi + build. Gerçek `DraftBoard` ve CSS'le sahte durumu çizen geçici bir önizleme sayfasında (sonra silindi) 1536×730 ve 420×800'de bakıldı. Telefondaki sağa taşma bu değişiklikten önce de var (havuzun filtre satırı; son commit'in hâliyle karşılaştırıldı).

### 8.42 Uygulama: pick yuvaları şerit

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Şerit | `index.css` `.pick-card` | Maçtaki kadro şeridiyle (§8.38-8.39) aynı dil: nötr zemin, dış kenarda sönük 3 px çizgi, iç ucu 12 px çapraz kesik, köşe yuvarlaması yok. Eski mavi/kırmızı 4 px kenar ve çerçeve kalktı; takım ekrandaki yerinden, tabeladan ve adın renginden belli. Splash, maske ve rol ikonu aynı. |
| Sıradaki yuva | `.pick-card.active` (`pick-turn`) | Eski dış parıltı (`box-shadow`) kesik kenarda kırpılıyordu. Yerine dış kenar çizgisi şeftali ile sönük arasında nabız atar, zemin hafif aydınlanır ("göz buraya" = şeftali). Hareket azaltma açıksa kenar sabit şeftali. |

Doğrulama: tsc + oxlint + 63 web testi + build. Gerçek `DraftBoard` ile sahte pick durumunu (dolu yuvalar, sıradaki yuva, rakibin ön izlemesi) çizen geçici önizleme sayfasında 1536×730'da bakıldı; sayfa silindi.

### 8.43 Uygulama: plan ekranı sade (tabela + şerit kart)

**İstek (kullanıcı, 2026-11-24):** Plan kartlarında çok fazla yazı var; uyum rozeti kalsın. Üst bant da henüz tabela dilinde değildi.

**Kavram:** 20 saniyede 7 kart × 2 cümle (~250 kelime) okunmuyordu. Kartta karar için gereken kadarı kalır (ad, uyum, bir satır kazanç, bir satır bedel); ayrıntı isteyen üstüne gelir.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Tabela | `PlanBoard` (`.hud.draft-hud`, `.plan-status`) | Draft tabelasının aynısı (§8.41): mavi solda, kırmızı sağda iki plaka (ad + seri noktaları + "Sen", koparsa bağlantı), ortada "Oyun planı · gizli", büyük süre ve 20 sn'lik süre çubuğu (`StepTimer` dışa açıldı, `totalSeconds`). Plakada ban satırının yerinde "Seçiyor…" / yeşil "Seçti ✓"; seçmeyi bekleyenin adı parlak. Alttaki "Rakip: seçti" satırı ve "Rakip planını maç sonunda görür…" cümlesi kalktı. Plan fazında seri bandı yok (`LobbyScreen` `ownBand`). |
| Kısa metin | `live/plans.ts` (`gain`, `cost`, `detail`) | Kartta 2-5 kelimelik ▲ kazanç (yeşil) ve ▼ bedel (kırmızı), tek satır, taşarsa "…". Eski tam cümleler `detail`'de, kartın `title`'ı. Dengeli'de bedel satırı yok. |
| Şerit kart | `index.css` `.plan-card` | Pick yuvasıyla aynı dil (§8.42): nötr zemin, solda 3 px çizgi, sağ alt köşe 12 px çapraz kesik, yuvarlama yok. `clip-path` outline'ı kırptığı için seçim sol çizgi + zeminle. |
| Şeftali dokunuş | `.plan-card` (kullanıcı, 2026-11-25) | Sol çizgi her kartta yarı saydam şeftali (`--pop-line`); üstüne gelince tam şeftali; seçili kartta çizgi ve ad şeftali, zeminde soldan şeftali ışık; kilitlenen daha parlak, diğerleri sönük. Şeftali sadece kartlarda (süre çubuğu mor kaldı). |

Doğrulama: tsc + oxlint + 63 web testi + build. Gerçek `PlanBoard` ile sahte plan durumunu çizen geçici önizleme sayfasında 1536×730'da ve 420 px'lik kutuda bakıldı (telefonda kartlar tek sütun; hiçbir öğe kutusundan taşmıyor, ölçüldü); sayfa silindi. Not: headless Chrome `--window-size=420` istense de pencereyi 504 px açıyor; önceki "telefonda sağa taşma" görüntülerinin bir kısmı bu olabilir, (b) işinde önce gerçek genişlikle ölçülmeli.

### 8.44 Uygulama: dar ekranda ban'lar sığar

**İstek (kullanıcı, 2026-11-25):** Çözünürlük düşünce draft tabelasındaki ban'lar ekrana sığmıyor.

**Ölçüm:** Ban satırı sabitti: 5 × 40 px + aralar = 224 px; plakanın iç boşluğuyla ~280 px gerekiyordu. Masaüstü düzeni 761 px'e kadar sürdüğü için pencere ~760-830 px arasında (kaydırma çubuğuyla; örneğin 1366 px laptopta %150-175 yakınlaştırma) ban'lar plakanın kesik kenarına taşıyordu. Ayrıca telefon düzeninde tabela yarım genişlikte kalıyordu.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Esneyen portre | `index.css` `.draft-plate .ban-slot` | Yuva `flex: 0 1 40px`, portre `width: 100%` + `aspect-ratio: 1` (boyut `ChampionIcon`'da satır içi olduğu için `!important`). Yer varsa 40 px, daralınca beşi birlikte küçülür, kare kalır; çapraz çizgi zaten yüzdeyle. Telefonda tavan 28 px (`flex-basis`), eskiden sabit 28 px'ti. |
| Kırmızı ban satırı | `.draft-plate .ban-row` | Kırmızı satır içerik genişliğinde sağa yaslıydı (`justify-self: end`); portreler esneyince içerik genişliği sıfıra düşüp telefonda nokta gibi büzüldü. Artık tam genişlik; `row-reverse` olduğu için ban'lar yine sağdan başlar. (§8.45 ölçümünde yakalandı.) |
| Telefonda tabela | `.hud.draft-hud` (≤ 760 px) | Telefon kuralı dosyada ortak `.hud` kuralından önce ve aynı güçteydi: `.hud`'un 3 sütunu onu eziyor, tabela yarım genişlikte kalıyordu (§8.41'den beri). İki sınıfla güçlendirildi; artık orta parça tam genişlik, iki plaka yarı yarıya. |

Doğrulama: tsc + oxlint + 63 web testi + build. Gerçek `DraftBoard` ile 10 ban'lı sahte durumu çizen geçici önizleme sayfasında içerik 1068/960/880/790/760 px (masaüstü) ve 700/468 px (telefon) genişliğinde ban satırının sınırları plakanınkiyle ölçüldü: hepsinde ban'lar plakanın içinde. Görüntüyle de bakıldı; sayfa silindi.

### 8.45 Uygulama: telefonda taşma (ölçüm + iç sıkışmalar)

**Bulgu:** "Telefonda sayfa sağa taşıyor" (§8.38'den beri bilinen) büyük ölçüde ölçüm hatasıydı: headless Chrome `--window-size` 500 px'in altına inmiyor (420 istenince 504 açıyor), görüntü kırpılıp taşma gibi görünüyordu. Gerçek telefon öykünmesiyle (Chrome DevTools protokolü: `Emulation.setDeviceMetricsOverride`, `mobile: true`, dokunma) davet, lobi, draft ve maç (karne dahil) 320/360/390 px'te ölçüldü: hiçbirinde `scrollWidth` görüntü genişliğini aşmıyor. Draft gerçek lobiyle (geliştirme rakibi lobi açtı, öykünen tarayıcı katıldı), maç kayıtlı bir replay'de zaman çizelgesi sona çekilerek.

Sayfa taşmıyordu ama dar telefonda iki iç sıkışma vardı:

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Tabela sayıları | `index.css` ≤ 560 px `.hud-team` | Kule/ejder/baron sayıları kill sütununun yanına sığmıyor, 360 px'te kırmızıda altın farkının üstüne biniyordu (mavide de, ama oradaki altın satırı görünmez yer tutucu). Telefonda plakanın altında kendi tam genişlik satırında (`'id kills' / 'stats stats'`, kırmızı ayna). |
| Kadro boşlukları | ≤ 560 px `.roster li`, `.roster-stats` | Portre-yazı arası 10 → 6, iç kenar 18 → 14, sütun arası 8 → 5. 390 px'te K/D ve altın yan yana sığar. |
| Kadro, dar telefon | ≤ 380 px `.roster-stats` | 360 px'te şerit ~150 px; altın yine kırpılıyordu ("10,("). Altın K/D'nin altına iner (iki tarafta da K/D üstte); şerit biraz uzar, hiçbir şey kırpılmaz. Tabelada sayı araları sıkışır, ikon 14 px (320'de baron kesiliyordu). |

Doğrulama: tsc + oxlint + 63 web testi + build; yukarıdaki öykünmeyle 320/360/390 px görüntüleri gözle kontrol edildi. Ölçüm betiği repoya girmedi (geçici).

### 8.46 Uygulama: süre dolunca seçili şampiyon kilitlenir

**Sorun (kullanıcı, 2026-11-25):** Ban ya da pick'te şampiyon seçiliyken "Kilitle"ye basmadan süre dolunca seçili olan değil, ban'da boş ban, pick'te rastgele şampiyon geliyordu. LoL'de seçili duran (hover) kilitlenir.

**Kavram:** Seçim zaten ön izleme olarak sunucuya gidiyordu (§8.32, en geç 300 ms'de bir, son seçim mutlaka gider), sunucu sadece doğrulayıp rakibe iletiyor, saklamıyordu. Artık sıradaki takımın son geçerli ön izlemesini adım numarasıyla hatırlıyor; süre dolunca önce ona bakıyor.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Hatırlama | `DraftSession._hover`, `Preview` | Geçerli ön izleme `(adım, şampiyon)` olarak tutulur; null şampiyon ("Ban yok" ya da bırakma) da kayıt. Adım numarası sayesinde hamle gelince eski adımınki kendiliğinden geçersiz (temizleme kodu yok). Sıra, hamleler ve süre değişmez (`On_izleme_durumu_degistirmez` testi aynen geçiyor). |
| Zaman aşımı | `DraftSession.Timeout` | Ban ve pick adımında: ön izleme bu adımınsa ve şampiyon hâlâ uygunsa (`CheckChampion`) o kilitlenir (`byTimeout: true`). Yoksa eski kural: ban'da boş ban, pick'te sıralı uygun listeden zarla. Swap ve plan değişmedi. |
| İstemci | — | Değişiklik yok: seçim zaten ön izleme olarak gidiyordu. |

Doğrulama: Domain 4 yeni test (ban'da ön izlenen ban'lanır, pick'te ön izlenen seçilir, bırakılan ön izleme eski kurala döner, önceki adımın ön izlemesi sonraki adıma taşınmaz); bütün .NET testleri (150 + 104 + 51 + 217) geçti. Uçtan uca: geliştirme rakibinin açtığı lobide telefon öykünmesiyle, şampiyon seçip süre doldurularak: Aatrox seçiliyken süre doldu → Aatrox ban'landı; Ahri sonra Akali seçilip süre doldu → Akali (son seçilen) ban'landı, Ahri havuzda kaldı.


### 8.47 Uygulama: alt sistem başına zar akışları (harita düzeni A)

**Sorun:** motor tek bir mulberry32 akışı kullanıyordu (52 çağrı). Bir alt sisteme yeni bir zar eklemek, ondan sonraki bütün zarları kaydırıyordu: harita düzeni (DESIGN.md §4.11) ya da bir F2 kararı, ilgisiz koridor gürültüsünü bile değiştirirdi. Yeni kuralın etkisi aynı seed'le "önce / sonra" ölçülemezdi.

**Kavram:** maç seed'inden alt sistem başına bir alt seed türetilir (seed + (akış + 1) × 0x9E3779B9, sonra murmur3 fmix32); her alt seed kendi mulberry32'sini besler. Örnek: orman akışına 1.000 zar eklense de koridor akışının ilk sayısı aynı kalır (test).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Akışlar | `Randomness/RandomStreams.cs` | `RandomStream`: Lanes, Jungle, Invade, Skirmish, Objective, Split, Siege, Catch, Towers, Layout (sonraki adım için). Numara alt seed'e girer: sıra değişmez, yeni akış sona eklenir. |
| Dağıtım | `MatchRun.cs` (`LaneRng`, `JungleRng`, …) | Her kural dosyası kendi akışını kullanır (dosya = alt sistem). `MatchRun` artık seed'i `MatchInput`'tan alır, dışarıdan `IRandomSource` almaz. |
| Savaş kill'leri | `ScheduleKills`, `ScheduleFightKills` | Akışı parametre alır: kurban/katil zarları savaşın sahibinden (istila, çatışma, objektif, kuşatma). |
| Parmak izi | `BalancedPlanFingerprintTests` | Yenilendi; Dengeli'nin bekçisi olarak kalır (yeni temel bu adım). |

**Ölçüm** (60.000 draft, ±1,0-1,4; önceki temel gank + istila turu, DENGE.md): Mavi %49,8 → %50,0, süre 29,6, kill 25,5 (aynı). Kimlikler Engage %53,3 → %53,6 · Poke %50,5 → %50,7 · Pick %49,8 → %49,6 · Koruma %51,0 → %50,8 · Dive %49,5 → %49,3 · Split %47,3 → %47,2. Erken comp %49,6 → %48,8 / 35'ten önce %31,3 → %30,1 ✓, scale comp kurtarıyor %33,7 → %34,7 ✓. Hepsi hata payı içinde: davranış aynı, sadece zarlar başka. Kenarda: Alistar %56,1, Lucian %44,8 (önceki ölçümlerde de kenardaydılar); bilinçli Draven %41,8, Pyke %41,9.

Doğrulama: 220 motor testi (3 yeni: aynı seed aynı akışlar, bir akış diğerini kaydırmaz, 100 seed × 10 akışta alt seed çakışmaz).

### 8.48 Uygulama: harita düzeni motorda ve ekranda (harita düzeni B)

**Sorun:** kimin nerede durduğunu ekran sabit kuralla tahmin ediyordu (`homeLane`: 14. dk'dan sonra bot ikilisi hep mid'de), motor ise adc'yi geç oyunda da alt koridorda sayıyordu (DESIGN.md §4.11).

**Kavram:** motor her takım için düzen seçer (Koridorlar, Grup, 1-4, 1-3-1) ve görünmez `layout` olayıyla bildirir. Ekonomi rol çiftleri olarak kalır (koridor akışı, CS: kişisel üstünlük, nerede farm ettiğinden bağımsız); düzen coğrafyayı belirler. Örnek: 27. dk'da Kırmızı mid'de Grup, Mavi 1-4 (Fiora üstte): Kırmızı'nın top'u da mid'de, üst koridorda Kırmızı'dan kimse yok → anlatıcı dakikasında Fiora üst kuleyi alır; Kırmızı grubu mid'de 5'e 4.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Seçim | `MatchRun.Layout.cs` | 14. dk'dan itibaren, dakikanın 1. saniyesinde: 2-3 dk'da bir ve bir önceki dakikada objektif / kuşatma olduysa. Ağırlıklı zar (taban 35/20/30/15), eğilimler: splitçi (top/mid split ≥ 2) yan koridorlara ×1,5, split 0 → 1-3-1 ×0,5; 2.000+ önde Grup ×1,5 / Koridorlar ×0,75, geride tersi; poke ya da engage toplamı ≥ 7 Grup ×1,3; 25. dk'dan sonra Koridorlar ×0,5. Aynı düzen aynı yerleşimle seçilirse olay yok. Kendi zar akışı (`RandomStream.Layout`): diğer alt sistemleri kaydırmaz. |
| Yerleşim | `Posts` | Koridorlar: top / ormanında / mid / alt / alt. 1-4: splitçi top ise üstte, mid ise altta; kalan dört mid'de. 1-3-1: top üstte, mid split ≥ 2 ise mid altta, değilse adc; kalanlar mid'de. Grup: beşi (ormancı dahil) tek koridorda: bu ya da sonraki dakika objektif varsa onun tarafı (ejder/Elder alt, Herald/Baron üst), yoksa rakibin en çok kule kaybettiği açık koridor. |
| Plan | `Tactics.cs` (`SplitLayoutTilt`, `GroupLayoutTilt`) | Split planı 1-4 ve 1-3-1 ağırlığını, Hızlı bitir Grup ağırlığını × (1 + uyum kazancı) (nötr ×2). |
| Kule fırsatı | `HasTowerOpportunity`, `TryPokePush` | Düzene göre koridorda bizden biri var, onlardan kimse yok. 14. dk'dan önce herkes standart yerinde. |
| Koridor anları | `Narrate`, `PlaySurprise` | Solo kill ve sürpriz, kahramanın durduğu koridorda, orada duran rakibe; olayın koridoru o yer. Rakip başka koridordaysa bütçe birikir. CS anlatımı rol eşleşmesi (birikmiş bilgi, bir an değil): olayın koridoru rolünki; kahraman başka yerdeyse metin yer söylemez ("Jinx CS farkı açıyor"). |
| Gank | `PlayGank` | Hedef, düzene göre o koridorda duran ilk yaşayan rakip (14. dk'dan önce aynı sonuç). |
| Kuşatma | `SiegeLane`, `SiegeEvent.Lane` | Grup düzeninde grubun koridoru (kapısı açıksa), yoksa en çok kulesi yıkılmış açık koridor. Sadece görüntü; ihtimal değişmedi. |
| Sözleşme | `MatchReplay.cs`, `types.ts` | Yeni `layout` olayı (`posts` yuva sırasıyla), `siege.lane`. Ekleme: sürüm 1 kalır; eski kayıtlarda ikisi de yok, ekran eski kurala düşer. |
| Ekran | `positions.ts` (`postsAt`), `engagement.ts` | Rol düzenin koridoruna; aynı koridordaki takım arkadaşları koridorun dik yönünde yan yana (10 birim), ikiden fazlaysa ikide bir geride; ormancı sadece Grup'ta koridorda. Kuşatma merkezi o koridorda savunanın inhibitör kulesinin önü. |

**Testler:** motorda 6 yeni (`LayoutTests`: 14. dk'dan önce düzen yok ve yerleşim düzene uyar, dört düzen de oynanıyor; solo kill/sürprizde katil ve kurban o koridorda; gank kurbanı o koridorda; kuşatma kapısı açık koridordan; Split ve Hızlı bitir eğilimi). Değişen testler: kule fırsatında "rakip koridorcu" artık düzene göre; rol dışı oynaklık maç sonu top puanından kule puanı çıkarılarak (kuleler iki tarafa da gürültü ekleyip oranı 1,20 → 1,05 örtüyordu); Split planının kule getirmesi sadece koridorda kule kalmışken yapılan split'lerde (düzen kuleyi split'ten önce düşürebiliyor). Parmak izi yenilendi. Ön yüzde 4 yeni (`layout.test.ts`: düzensiz eski kural, Koridorlar'da bot ikilisi altta, Grup'ta beşi aynı koridorda ve üst üste binmeden, kuşatma koridorunda).

**Ölçüm** (60.000 draft; önce → sonra, §8.47 temeli): Mavi %50,0 → %49,8, süre 29,6 → 28,4, kill 25,5 → 24,2, **kule 6,4 → 11,4**, kuşatmayla 35'ten önce biten %49,0 → %57,5 (24. dk: %17,2 → %29,4, Baron sonrası kuşatma), ruh alınan maç %48,2 → %40,7. Kimlikler Engage %53,6 → %53,9 · Poke %50,7 → %48,6 · Pick %49,6 → %50,6 · Koruma %50,8 → %51,1 · Dive %49,3 → %50,6 · Split %47,2 → %47,8. Erken comp %48,8 → %49,9 / 35'ten önce %30,1 → %35,0 ✓, scale comp kurtarıyor %34,7 → %33,1 ✓. 15. dk 3.000-4.999 önde %68,5, 5.000+ %79,7 ✓. Uçlar: Alistar %55,8; Pyke %42,4, Draven %42,1 (bilinçli). Poke'un düşüşü: K6 poke itişi artık tek kule yolu değil, boş koridorlar herkese kule veriyor. **Açık (kullanıcıya):** kule sayısı iki katına yaklaştı (gerçek maçlardaki sayı timeline'lardan henüz ölçülmedi), kapı (dış + iç) erken açıldığı için kuşatma sıklaştı; C adımı (kişi sayısı → kule baskısı) bunu ayarlayacak.

### 8.49 Uygulama: kule baskısı (harita düzeni C)

**Sorun (B'nin ölçümü, §8.48):** boş koridorda kule kesin düşüyordu; düzen koridorları eskisinden çok daha sık boş bıraktığı için kule 6,4 → 11,4, kapı (bir koridorda dış + iç) 19,1 → 15,7. dk'ya çekildi ve kuşatmayla biten %49 → %57,5 oldu. Öbür uçta savunan tek kişi bile kuleyi her zaman tutuyordu: Grup'un kazancı yoktu, sadece bedeli vardı.

**Kavram:** anlatıcı dakikasında koridordaki müsait kişi sayıları (düzene göre) kule ihtimaline döner. Karşıda kimse yoksa 1 kişi %20, ek kişi başına +%15 (en fazla %60); savunan varsa sadece sayı üstünlüğüyle, fark başına %10 (en fazla %40); içerideki kule daha zor (iç ×0,5, inhibitör ×0,35). Örnek: Mavi mid'de Grup (5), Kırmızı'dan mid'de tek kişi: dış kule dakikada %40, iç %20; Kırmızı'nın boş bıraktığı üst koridorda Mavi'den kimse yoksa orada bir şey olmaz, Kırmızı'nın top'u Mavi'nin boş üst koridorunda tek başına dış kuleye %20.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| İhtimal | `MatchRun.Towers.cs` (`TowerChance`, `TryLaneTower`) | Önce önde olan taraf, sonra diğeri; zar sadece ihtimal varsa, kule akışından (diğer zarları kaydırmaz). Sayı üstünlüğüyle düşen kulenin metni "… sayı üstünlüğüyle …". Poke itişi (K6) aynı. |
| Ayar | aynı dosya, sabitler | İlk deneme (boş %35 + %20, en fazla %85; üstünlük %15, en fazla %60; iç ×0,7, inhibitör ×0,5) kuleyi 9,3'e indirdi ama kuşatma %58'de kaldı: koridordan gelen kule 4,9 (B'den önce 1,4), kapı 16,5. dk. İkinci deneme (yukarıdaki değerler): koridordan 3,1, kapı 17,9. dk. |
| Ormancı gank'ı | `PlayGank` | Grup'taki ormancı başka koridora gank atarsa 20 sn grubunda sayılmaz (support'un kuralının aynısı; lane fazında ormancının yeri boş olduğundan farm değişmez). |
| Testler | `TowerTests` | Boş koridor kulesinde karşıda müsait kimse yok; sayı üstünlüğü kulesinde bizden müsait olan daha çok (aynı koridora gank atan ormancı koridorda sayılır) ve en az bir kez oluyor; `TowerChance` tablosu (10 durum). Parmak izi yenilendi. |

**Teşhis yöntemi** (geçici test, repoya girmedi): kulenin kaynağı (savaş sonrası / boş koridor / üstünlük / split / poke) ve ilk kapının dakikası, aynı test takımlarıyla 3.000 maçta; B'den önceki motor ayrı bir git worktree'de aynı testle.

**Ölçüm** (60.000 draft; A → B → C): kule 6,4 → 11,4 → **7,6**, kuşatmayla biten %49,0 → %57,5 → **%54,3** (24. dk %17,2 → %29,4 → %22,0), süre 29,6 → 28,4 → **28,9**, kill 25,5 → 24,2 → 24,5, ruh alınan maç %48,2 → %40,7 → %44,4. Kimlikler: Engage %54,1 · Poke %49,6 · Pick %50,6 · Koruma %51,0 · Dive %50,0 · Split %47,2. Erken comp %50,1 / 35'ten önce %33,7 ✓, scale comp kurtarıyor %33,2 ✓, 15. dk 3.000-4.999 önde %69,3. Kenarda: Alistar %56,2; bilinçli Pyke %42,9, Draven %41,9.

### 8.50 Uygulama: konumlu yakalanma, ormanda savaş, arkadan kapatma (harita düzeni D)

**Sorun:** yakalanma sadece bir kill'di: yeri yoktu (metin rolün sabit koridorunu söylüyordu), ekranda kimse kurbana yürümüyordu, ormanda savaş hiç çıkmıyordu; yan koridordaki oyuncunun objektif savaşına bir etkisi yoktu.

**Kavram:** (D1) yakalanmanın yeri: kurban koridorunda takım arkadaşlarıyla birlikteyse o koridor, yalnızsa (1-4'ün splitçisi, 1-3-1'in yanları) ya da ormancıysa avcının ormanı (koridoruna göre üst / alt yarı); yakındakiler yardıma gelebilir, gelirse küçük savaş. (D2) objektif savaşına çukurun öbür ucundaki yan koridordan gelen arkadan kapatır. Örnek: 1-4'te Fiora üstte tek, Kırmızı ormanında kuşlarda Elise + Lee Sin onu yakalar, yardıma gelen yok → kill; aynı dakikada ejder savaşında Fiora üstte olduğu için Mavi d +1, Mavi kazanırsa "Fiora arkadan dolandı, Jinx düştü".

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Yer | `MatchRun.Pick.cs` (`CatchSpot`, `JungleHalfCamp`) | Mavi'nin ormanı: üst yarı kurtlar, alt yarı kuşlar; Kırmızı'nın tersi (kamp koordinatlarından). Mid'de ya da ormancıysa yarı zarla. Metin "Kırmızı ormanında" / "orta koridorda". |
| Avcılar | `PlayLocatedCatch` | Katil (en yüksek pick'li müsait) + %50 bir müsait takım arkadaşı (asist). Düz yakalamada avcılar 20 sn koridorlarında yok. |
| Yardım ve savaş | `CatchHelpers` | Koridordakine o koridordaki müsait takım arkadaşları, ormandakine kendi ormancısı; her biri %50. Gelirse nehir çatışmasının hesabı (bölen 6, K7), kazanan 1-2 kill, herkes 25 sn meşgul; log satırı "X Kırmızı ormanında yakalanmak üzereydi, Y yardıma geldi: 2v2, Mavi kazandı". |
| Objektif öncesi pusu | `PlayPreObjectiveCatch` | Yer: avcının ormanı, objektifin yarısında (ejder/Elder alt, Herald/Baron üst). Yardım yok (ayarı faz H3'te). |
| Arkadan kapatma | `MatchRun.Objectives.cs` (`Flankers`, `ScheduleFightKills` opener) | 14. dk'dan sonra, ejder/Elder'de üstte, Herald/Baron'da altta duran (takım başı ≤ 2): d kişi başı +1; kazanırsa ilk kill (t+2) onun, kurban kaybedenlerin en zengini. Son savaşta yok. İlk deneme 14. dk'dan önce de çalışıyordu (lane fazında top her ejderde "arkadan geliyordu"); düzen kavramı gibi 14. dk'ya bağlandı. Açılış kill'inin lambda'sı ilerleyen değişkeni yakalıyordu (kill t+3,5'e kayıyordu): değer kopyası. |
| Sözleşme | `MatchReplay.cs`, `types.ts` | `catch` (victim, hunters, helpers, lane / jungle + camp, probability, lead, tail) ve `flank` (objective, flankers). Ekleme; sürüm 1. |
| Ekran | `engagement.ts` | `catch`: katılanlar ormandaysa o kampta savaş dizilişinde, koridordaysa ön hatta. `flank`: arkadan gelen savaştan 9 sn öncesine kadar koridorunda kalır, sonra (yetişemezse hızlanarak) çukurdan rakip üsse doğru 45 birimlik noktaya: geç ve arkadan. |

**Testler:** motorda 3 yeni (`LocatedCatchTests`: yer kuralı, ormanda savaş oluyor, savaş kill'leri katılanlar arasında; yalnız yan koridorcu rakip ormanında yakalanır; arkadan kapatma 14. dk'dan sonra, çukurun öbür ucundan, açılış kill'i arkadan gelenin). Değişen: kule testinin "uzakta" yardımcısı `catch`'i biliyor; lane fazı altın testi 14. dk karesinden 13. dk karesine (13:30'daki Herald savaşı artık düzen dönemine ait). Parmak izi yenilendi. Ön yüzde 2 yeni (ormanda yakalanmada herkes kampta; arkadan gelen önce koridorda, sonra rakibin arkasında).

**Ölçüm** (60.000 draft; C → D): Mavi %50,0, süre 28,9 → 28,2, kill 24,5 → 24,3, kule 7,6 → 7,4, kuşatmayla biten %54,3 → %60,6, **yakalanma 1,43 → 0,86 (ödül 497 → 392)**, 15. dk 5.000+ önde %79,7 → **%82,5**, 3.000-4.999 %69,3 → %71,7. Kimlikler Engage %54,7 · Poke %49,6 · Pick %50,3 · Koruma %50,7 · Dive %50,0 · Split %46,9. Erken comp %51,1 / 35'ten önce %37,5 ✓, scale comp kurtarıyor %33,2 → %29,9 ✓. Kenarda: Alistar %55,7; bilinçli Draven %42,4, Pyke %41,7.

**Açık (kullanıcıyla):** yakalanma geride olanın geri dönüş aracıydı (§16.9, faz D'de önde olanı köreltmek için); yardım gelince seyrekleşti ve kartopu büyüdü (5.000+ önde %82,5, hedef %70-80). Deneme (10.000 draft, ±1,4): yardım %50 → %25 → yakalanma 1,09, 5.000+ önde %81,7, kuşatmayla biten %58,1: tek başına yetmiyor. Diğer aday: arkadan kapatmanın "ilk kill carry'ye" kuralı (objektifi genelde önde olan kazanır, carry'nin shutdown'ı da ona gider). Kod ölçülmüş hâlinde (%50) bırakıldı.

### 8.51 Uygulama: D'nin denge turu, yardım geç gelir

**Sorun (§8.50'nin ölçümü):** konumlu yakalanmada yardım gelince kurban da küçük savaşa giriyordu. Avcılar geride olan takımdan olduğu için savaşı genelde önde olan kazanıyordu: yakalanma geri dönüş aracı (§16.9) olmaktan çıkıp kartopuna döndü (15. dk 5.000+ önde %82,5, hedef %70-80).

**Kavram:** yardım geç gelir. Pusuyu kuran anı seçer: kurban yine düşer, yardıma gelenler ancak ardından yetişir. Kalan avcılarla yardımcılar arasında küçük bir savaş olur, kazanan 1 kill alır. Örnek: Jinx mid'de yakalanır, Elise kill'i alır; Lulu yardıma gelir ama geç kalır, 2v1 savaşı Lulu kazanırsa Elise'yi indirir (takas), Kırmızı kazanırsa Lulu da düşer.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kural | `MatchRun.Pick.cs` (`PlayLocatedCatch`) | Kurbanın kill'i t'de (metin "yakalandı", düz yakalanmayla aynı); savaş avcılar × yardımcılar (kurban yok), bölen 6, K7; tek kill t + 2,5'te. `CatchMaxKills` (1-2) → `CatchFightKills` (1). `catch` olayının metni "X yardıma geldi ama geç kaldı: 2v1, Mavi kazandı", kill'den sonra eklenir (log sırası). Sözleşme değişmedi. |
| Arkadan kapatma | — | Dokunulmadı: ayrıştırmada etkisi gürültü içinde (DENGE.md). |
| Teşhis | geçici | D'nin parçaları tek tek kapatılarak ölçüldü (DENGE.md, bu tur); kod ölçülen hâliyle kaldı. |

**Testler:** `LocatedCatchTests` yardımlı yakalanmada kurbanın t'de "yakalandı" kill'ini ve savaşın en fazla 1 kill'ini (avcılarla yardımcılar arasında) bekler. Parmak izi yenilendi. 239 motor testi geçti.

**Ölçüm** (60.000 draft): 15. dk 5.000+ önde %82,5 → %80,3 (C'de %79,7), yakalanma 0,86 → 1,43, kuşatmayla biten %60,6 → %55,3; ayrıntı DENGE.md.

### 8.52 Uygulama: maç içi karar anı, ejder (F2)

**Kavram (DESIGN.md §4.10 ②):** maç tek seferde simüle edilmiyor. Sunucu ilk cevapsız karar anına kadar simüle eder, oynatma orada durur, iki oyuncu gizli seçer; seçimler listeye eklenince maç **baştan, aynı seed ve yeni listeyle** yeniden simüle edilir. Ara durum saklanmaz: seed + cevaplar yeter. Her alt sistemin kendi zar akışı (§8.47) ve kararın kendi saniyesinden önce hiçbir şeyi değiştirmemesi sayesinde karardan önceki olaylar birebir aynı kalır. Örnek: 13:30'da iki takım ejder kararını verir; 14:30'daki ejder savaşı Mavi savaş × Kırmızı takas ise savaşsız: Mavi ejderi rakipsiz alır, Kırmızı üst koridorda grup baskısı yapar.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Motor sözleşmesi | `Engine/Decisions.cs`, `MatchInput.Decisions`, `IMatchSimulator.Play` | `DecisionKind` (Dragon), `DecisionOption` (Fight, Trade), `DecisionAnswer`, `DecisionPoint` (index, t, fightT, objektif, iki tarafın varsayılanı), `MatchProgress` (sonuç ya da bekleyen karar + karar anından önceki olaylar ve kareler). `Simulate` cevapsız kararda planın varsayılanını oynar (denge aracı, testler); `Play` orada durur. |
| Karar kuralı | `Simulation/MatchRun.Decisions.cs` | Objektifi 15. dk ve sonrası olan ejder/Elder; karar sonucundan 60 sn önce (dakikanın 30. saniyesi). Savaş × savaş: `PlayObjective` dokunulmadan (zar atılmadan önce dallanır). Savaş × takas: rakipsiz objektif (`ObjectiveEvent.Contested = false`, ihtimal 1; puan, altın, buff, ejder sayısı savaşla alınmış gibi, kill yok), alan takım 12 sn sonra alt koridoru iter; takas eden karar anında kule koridorunda (üst, kulesi kalmadıysa orta) Grup'a geçer ve objektif saniyesinde iter. İtiş kule baskısının kuralıyla (`TowerChance`, boş koridor), kule akışından; kule düşmezse takas eden 3 CS'lik dalga farmı (`cs` olayı). Takas × takas: yaşayan herkes 3 CS, objektif 1 dk sonra kararsız savaşla (`_noDecision`). Takasta objektif öncesi pusu yok. |
| Varsayılan | `Tactics.cs` `PlanKnobs.DragonCall` | Split takas, diğerleri savaş. Dengeli × Dengeli savaş × savaş: denge raporu F2 öncesiyle **bayt bayt aynı** (10.000 draft, diff). |
| Domain | `Domain/LiveMatch.cs`, `Series.Live`, `Lobby` | `LiveMatch` (seed, cevaplar, bekleyen karar, `ResumeGameSecond`), `PendingDecision` (gizli seçim, tek seferlik, son an, `Timeout` seçmeyene varsayılanı yazar). Lobby'de tek kapılar: `StartMatch`, `AskDecision`, `Decide` (oyuncu hamlesi, tekrar korumalı), `CommitDecision`; `Advance` kararın süresini de işler. `RecordGame` / `Forfeit` canlı maçı kapatır. Maç sürerken `Ready` reddedilir (draft hâlâ açık). |
| Application | `PlayMatch.Advance`, `Current` | Kilit altında: draft yeni bittiyse seed (CSPRNG) ve `StartMatch`; cevap hazırsa `CommitDecision`; sonra `Play`. Bekleyen karar varsa son an = şimdi + (karar anı − kaldığı yer) / 20 + 15 sn + 2 sn pay: oynatmanın karar anına varacağı tahmini an (hızlı izleyen yavaşı bekler; ileri saran erken seçebilir). Bitti ise eski akış (kayıt + `RecordGame`). `Current`: yeniden bağlanana o ana kadarki belge (durum değişmez). |
| Sözleşme | `MatchReplay.cs`, `LobbyDtos.cs`, `DraftHub` | Yeni `decision` olayı (index, kind, objective, blue, red: replay'de kararlar açık), `objective.contested`. Canlı belge `MatchProgress` (version, gameNumber, blueTeam, events, goldFrames, decision; sonuç, karne, plan, seed yok). Lobi durumunda `live: { gameNumber, decision: { index, kind, t, deadline, blueChosen, redChosen } }` (hangi seçenek gizli); maç sürerken `draft` null. Hub: `Decide("fight" | "trade", actionId)` (hamle kovası), bağlanınca bekleyen kararın belgesi sadece o bağlantıya. Ekleme: sürüm 1. |
| Ekran | `MatchPlayer` (`hold`), `DecisionPanel`, `LobbyScreen`, `engagement.ts` | Oynatıcı karar anında durur (bitti sayılmaz, karne yok), oraya varınca panel: başlık + geri sayım, tek satır (senin gözünden altın, ejder, ayakta), iki şerit seçenek (plan kartının dili), "Rakip seçti / düşünüyor". Canlı ve bitmiş maç aynı yerde, aynı anahtarla (maç numarası): maç bitince oynatıcı kaldığı yerden tam belgeyle sürer. Rakipsiz objektifte çukura sadece alan takım gider. Oynatıcının yardımcıları ortak `Tape` tipiyle (bitmiş ya da canlı belge). |
| Geliştirme rakibi | `web/scripts/rakip.mjs` | Karar anında yazı-tura; maç sürerken başka hamle yok. |
| Denge aracı | `tools/LolDraft.Balance/DecisionBalance.cs` (`--decisions`) | Maç sunucudaki gibi parça parça (Play → cevap → Play), seçimler yazı-tura; karar anındaki altın durumuna göre (önde / başa baş / geride, 1.500) savaş/takas matrisi. |

**Testler:** motorda 6 yeni (`DecisionTests`: dört cevapta da karardan önceki olaylar birebir aynı; cevaplanmış Play = Simulate, varsayılan plandan; karar sadece 15. dk sonrası ejder/Elder; savaş × takas rakipsiz objektif + takas kulesi; takas × takas objektif sonra kararsız; plan varsayılanı). Değişen: düzen eğilimi testi karar anındaki düzenleri saymaz (Split ejderi bırakır); `GoldTests` yeni `MatchRun` imzası; mimari testi yeni dış tipler; parmak izi yenilendi (yeni `decision` olayı; sonuç aynı). Domain 5 yeni (`LobbyDecisionTests`). Api: hub testi maçı karar anlarıyla sonuna kadar oynar (gizlilik, geçersiz / ikinci seçim, belgede sonuç-plan-seed yok, olaylar karar anından önce, kararlar maç belgesinde); yeniden bağlanan aynı belgeyi alır; saat testi seçmeyenin varsayılanıyla maçı bitirir. Web 3 yeni (`decision.test.tsx`). Toplam: motor 245, Domain 155, Api 105, Gateway 51, web 72.

**Uçtan uca:** API + gateway yerelde, iki geliştirme rakibi gateway üzerinden bo1: draft, plan (Split × Hızlı bitir), 3 karar (takas × savaş, takas × takas, savaş × savaş), iki tarafta aynı maç kimliği ve skor; replay'de üç `decision` olayı, rakipsiz ejder ve takasın dalga farmı. Arayüzün kendisi (panel) tarayıcıda gözle denenmedi: kullanıcının gözünde.

**Ölçüm:** DENGE.md, ejder kararı.

### 8.53 Uygulama: mini savaş ve geç oyun kararı (F3)

**Kavram:** (1) takım savaşı artık "kazanan 1..n kill alır" zarı değil, ölüm ölüm ilerleyen bir mini savaş: kazananı yine savaş ihtimali belirliyor (denge eğrisi aynı kalıyor), savaşın içi gerçek timeline verisinden. Kaybeden de kill alabiliyor, savaş dönebiliyor, ilk düşen ve kill'i alan rol ağırlıklı, arkadan dolanan savaşı açıp arka sırayı vuruyor. Örnek: ejder savaşını Mavi kazanır (2 kill), Kırmızı'nın Thresh'i önce Mavi'nin Lulu'sunu indirir ("savaş döndü"), sonra Mavi'nin Lee Sin'i ve Jinx'i iki kill alır; ejder Mavi'nin. (2) Geç oyunda 24:30'da bir karar: split mi, grup mu; seçim takımın harita düzenini 3 dakika tutuyor.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Analiz | `data-pipeline/07_fights.py` → `out/fights.json` | Kill'ler zaman (12 sn) ve konumla (2.500 birim) savaşlara zincirlenir; iki tarafta en az 3 kişi görünen takım savaşı. Kill dağılımı, takas, ilk kill, altın eğrisi, rol sırası, objektif (DENGE.md tablosu). Saf Python, 05_economy.py'nin süzgeci (dereceli, 15 dk+). |
| Mini savaş | `Simulation/MatchRun.Teamfight.cs` (`ScheduleFightKills`, `PlayFightKill`) | Kazananın kill sayısı eski kuralla aynı (1..max). Kaybedenin kill'i: objektif ve son savaşta, kazanandan az, kazananın hepsini düşürmez; ağırlıklar 0/1/2 %55/37/8 (gerçek %26/55/16 motorda fazla birikiyordu, DENGE.md). Kaybeden kill aldıysa ilk kill ⅓ onun. Sıra karıştırılır (Fisher-Yates), her kill kendi anında yaşayanlar arasından: kurban rol ağırlığıyla (ilk düşen ayrı tablo), katil rol ağırlığıyla. Kuşatma ve throw kesin savaş: takas yok. Zarlar savaşın sahibinin akışından (objektif, kuşatma). |
| Arkadan kapatma | aynı yer | Asıl hâli (§4.11 D): arkadan dolanan kazanan taraftaysa savaşı o açar, kurban arka sıradan (mid, adc ×3); eskiden kaybedenin en zengini. Dönen savaş arkadan kapatmayla birlikte olmaz. |
| Geç oyun kararı | `MatchRun.Decisions.cs` (`PlayLateDecision`, `Resolve`) | 25. dakikanın 30. saniyesinde, seçenekler `Split` / `Group`. Split → 1-4 (`Posts`), Grup → Grup (`GroupLane`); düzen kararın dakikası dahil 3 dakika tutulur, sonra seçici kaldığı yerden. Aynı saniyedeki ejder kararının takası düzeni üstüne yazabilir (önce geç oyun çözülür). Varsayılan: Split planı split, Hızlı bitir grup, diğerleri splitçinin split etiketi ≥ 2 ise split. `Resolve` ortak adım: cevap girdide mi, yoksa dur ya da varsayılan; olay cevapla yazılır. |
| Baron kararı | — | Denendi (ejderin aynası: takas alt koridorda, alan üstü iter), ölçümde savaş her durumda ~10 puan iyi: geri alındı. `PitSide` / `FarSide` genel kaldı (Baron'un "beklet"i için). |
| Sözleşme | `Decisions.cs`, `MatchReplay.cs`, `LiveMatch.cs`, `DecisionNames.cs` | `DecisionKind.LateGame` (`lateGame`), seçenekler `split` / `group`; `DecisionPoint.Objective` ve `decision` olayının `objective` alanı geç oyunda null. Ekleme: sürüm 1. Hub `Decide` türüne uymayan seçeneği `invalid_decision` ile reddeder (Domain `MatchDecisions.Allows`). |
| Ekran | `DecisionPanel.tsx` | Geç oyunda başlık "Geç oyun kararı", "3 dakika", seçenekler Split (splitçi yanda, dört kişi grup) ve Grupla (beş kişi tek koridorda). |
| Denge aracı | `DecisionBalance.cs` | `--decisions` karar türü türü ayrı rapor. |
| Geliştirme rakibi | `rakip.mjs` | Türe göre yazı-tura (ejder savaş / takas, geç oyun split / grup). |
| Önceki iki tutarsızlık | `MatchRun.Pick.cs` | Mini savaş zarları kaydırınca görüldü: (a) objektif öncesi pusuda avcı meşgul sayılmıyordu (anlatıcı onu koridorda anlatıyordu): 20 sn `MarkAway`. (b) Yardım geç gelince (§8.51) kurban meşgul listesinden çıkmıştı: yeniden 25 sn. |

**Testler:** motorda 2 yeni (`DecisionTests`: geç oyun kararı düzeni üç dakika tutar; kararlar türlerine göre yerinde) ve değişenler: objektif testi mini savaşa göre (kazanan ≤ max, kaybeden kazanandan az, takas ve dönen savaş oluyor), son savaş testi, yakalanma testi (pencere sadece yakalanma savaşının metni), karar testleri türe göre cevap seçer. Parmak izi yenilendi (motor bilerek değişti). Domain 1 yeni (geç oyun sadece split / grup kabul eder). Api: hub testi seçenekleri belgeden okur (mavi ilkini, kırmızı ikincisini seçer). Web: panel geç oyun başlığı ve seçenekleri. Toplam: motor 246, Domain 156, Api 105, Gateway 51, web 72.

**Uçtan uca:** API + gateway yerelde, iki geliştirme rakibi gateway üzerinden bo3 (3 maç, 13 karar: ejder ve geç oyun, reddedilen hamle yok); replay'de `lateGame` olayı (objektif null, iki taraf split) ve takımlı savaşlar.

**Ölçüm:** DENGE.md, mini savaş ve geç oyun kararı.

### 8.54 Uygulama: tünel modu (sunucusuz arkadaşla test)

**Kavram:** sunucu kiralamadan, kendi bilgisayarından oynamak. Cloudflare'in ücretsiz "quick tunnel"ı rastgele bir `https://<ad>.trycloudflare.com` adresi verir; arkadaş o adresten girer. Bilgisayar açık kalmalı, adres her açılışta değişir. Kalıcı çözüm yine §8.20 (kiralık sunucu + alan adı).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Yol | `docker-compose.tunnel.yml` | Tarayıcı → Cloudflare (TLS) → `tunnel` konteyneri (cloudflared, edge ağında) → caddy:80 → gateway. cloudflared bilgisayara kurulmaz, konteyner. Başlat: `docker compose -f docker-compose.yml -f docker-compose.tunnel.yml up -d --build`; adres: aynı dosyalarla `logs tunnel`. |
| İstemci IP'si | `deploy/Caddyfile.tunnel` | Caddy'ye bağlanan hep cloudflared; olduğu gibi kalsa iki oyuncu aynı IP kovasına düşer (draft ekranı açılırken ~170 portre: global 100 / 10 sn sınırı ikisine birden). Caddy gerçek IP'yi `Cf-Connecting-Ip`'den `X-Forwarded-For`'a yazar. Taklit edilebilir başlık: güvenli olması Caddy'nin hiçbir portunun bilgisayara açılmamasına bağlı (`ports: !reset []`). `X-Forwarded-Proto: https` (yoksa gateway'in HTTPS yönlendirmesi döngüye girer). |
| Host | aynı dosya | `AllowedHosts=*.trycloudflare.com` (Cloudflare alt alan adları; `*` production'da açılışı durdurur, §8.20). |
| Geliştirme rakibi | `rakip.mjs` | Davet kodu önce linkin `/l/` yolundan aranır: tünel adresindeki uzun kelime ("attitudes-participating") 22 karakterlik kod sanılıyordu. |

**Uçtan uca:** tünel adresinden sayfa, `/api/champions`, portreler 200; güvenlik başlıkları (HSTS, CSP) geliyor; iki geliştirme rakibi tünel üzerinden bo1 (5 karar, maç kaydı `/m/...`).

### 8.55 Uygulama: büyük ekranda arayüz ölçeği

**Kavram:** yerleşim laptop ekranına göre çizildi (içerik en fazla 1.100 px, harita 680 px, draft 600 px, yazılar sabit). Büyük monitörde hepsi küçük kalıp ortada duruyordu. Çözüm otomatik "Ctrl +": bütün sayfa aynı oranla büyür, yerleşim her ekranda laptoptaki gibi kalır. Örnek: 2560 × 1440 monitörde tarayıcının içi ~2560 × 1300 → ölçek 1,5 → sayfa kendini 1.707 × 867'lik bir ekranda sanır, harita ~960 px.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Ölçek | `index.css` `:root --ui`, `.app { zoom }` | Basamaklı, hem genişlik hem yükseklik: ≥ 1800 × 900 → 1,25; ≥ 2400 × 1200 → 1,5; ≥ 3400 × 1800 → 2. Yükseklik şartı haritanın taşmaması için (ölçeklenmiş sayfa en az ~1.440 × 720 görür). Sürekli (vw'ye bağlı) ölçek yerine basamak: ara boyutlarda bulanık yazı ve kayan yerleşim olmasın. Telefon / tablet eşikleri (≤ 980 px) ölçek 1'de, etkilenmez. |
| Ekran birimleri | `index.css` (6 yer) | Standart `zoom` altında `100vh` / `100vw` de ölçekle büyür (Chrome'da denendi: 1,5 zoom'da 100dvh → 1,5 × ekran). Ekrana bağlı her değer `var(--ui)`'ye bölünür: harita genişliği, draft yüksekliği, ana sayfa taşmaları, başlık boyutu, `.app` yüksekliği. |
| JS ölçümleri | — | Tek ölçüm altın grafiğinde ve orantı (`clientX - left) / width`): zoom'dan etkilenmez. |

**Kontrol:** web 72 test, tsc, build; tünel üzerinden headless Chrome ekran görüntüleri: 1366 × 768 eskisiyle aynı, 1920 × 950 ana sayfa 1,25, 2560 × 1440 maç ekranı 1,5 (harita ve kadrolar ekrana sığıyor). Draft ekranı canlı lobi gerektirdiği için gözle denenmedi.

### 8.56 Uygulama: swap tabelası, logosuz üst şerit

**Kavram:** swap fazı draft ve plan gibi kendi tabelasında (kullanıcı notu: üst bant tabela dilinde değildi). Ayrı ince seri bandı ve düz "Yuva değişimi · süre · açıklama" satırı yerine aynı yayın tabelası: iki takım plakası (ad, seri noktaları, "Sen", bağlantı), altında "Düzenliyor…" / "Kilitledi ✓"; ortada seri rozetleri, "Yuva değişimi" ve 30 sn'lik süre çubuğu. Nasıl yapılacağı tabelanın altında tek satır. Ayrıca üst şeritteki mor "LD" kutusu kalktı, sadece "LoL Draft" yazısı.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Tabela | `SwapBoard.tsx` | `PlanBoard`'un plakası ve `StepTimer` (varsayılan 30 sn = swap süresi, Domain `DraftTimings.Default`); stil ortak (`draft-hud`, `plan-status`). Kilit durumu plakada; kadro başlığındaki "· kilitledi / · düzenliyor" kalktı (iki yerde aynı bilgi). |
| Seri bandı | `LobbyScreen.tsx` | Swap da `ownBand`: seri bilgisi tabelada (`seriesHeader`), ince seri bandı artık draft boyunca hiç çıkmaz. |
| Silinen | `index.css`, `Layout.tsx` | `.brand-mark` ve kullanılmayan `.draft-bar`. |

**Kontrol:** web 72 test, tsc, build, oxlint; gateway tek başına güncellendi (`--no-deps`: API ve lobiler yeniden başlamadı); üst şeridin ekran görüntüsü. Swap tabelası canlı lobi gerektirdiği için gözle denenmedi (parçalar plan tabelasıyla aynı).

### 8.57 Uygulama: ban sırası plakada, rol temizliği (kullanıcı notları, 2026-11-28)

**Kavram:** arkadaşla ilk oyundan notlar. (1) Ban sırasının kimde olduğu net değildi: yanıp sönen sadece küçük ban yuvasıydı. Artık sırası olan takımın büyük plakası takım renginde yavaşça dolup söner (rahatsız etmeyen ışık: kırmızı %16; mavi daha açık tonda %30, çünkü lacivert zeminde aynı oranlı mavi kayboluyordu, kullanıcı) ve alt kenarında takım renginde 2 px çizgi birlikte yanar; yuvanın kendi işareti yok (önce ince şeftali çerçeve vardı, kullanıcı: güzel durmuyordu, kalktı). (2) Bazı şampiyonlar o rolde "alakasız" duruyordu: rolleri veriden çıkarıldı (kullanıcı isteği = veri onayı). O rolde seçilirse artık rol dışı (cezalı, oynak).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Plaka nabzı | `DraftBoard.tsx` (`banning`), `index.css` (`plate-turn`) | Sadece ban sırasında (pick'te yuva zaten nabız atıyor; plan/swap'ta iki plaka birden "aktif" olabilir, ikisi birden yanıp sönmesin). Dış parıltı değil iç katman: plakanın `clip-path`'i dış gölgeyi kırpar; `::after` z-index −1 (clip-path ayrı katman yapar: ışık zeminin üstünde, yazı ve portrelerin altında). Hareket hassasiyetinde kapalı. Kullanılmayan `glow` animasyonu silindi. |
| Roller | `data/champions.json` | Hwei: mid (sup çıktı) · Heimerdinger: top, mid (sup çıktı) · Cho'Gath: top · Jayce: top · Pantheon: sup, top (mid çıktı) · Ryze: mid (top çıktı). Havuz: top 50, mid 46, sup 36. |

**Kontrol:** web 72, .NET (Domain 156, motor 246, Gateway 51, Api 105); canlı draft'ta ekran görüntüsü (tarayıcı CDP ile lobiye katıldı, ban sırası kırmızıda: plaka iki karede farklı parlaklıkta). Denge: DENGE.md, rol temizliği. Not: rol verisi API'de; sunucuya geçmesi için API yeniden başlamalı (açık lobiler kapanır).

### 8.58 Uygulama: plan süresi 45 sn, kilidi açıp değiştirme

**Kavram:** kullanıcı notu: 20 sn yedi kartı okuyup seçmeye yetmiyordu; bir de kilitledikten sonra (rakip henüz seçmemişken) fikir değişirse geri dönülemiyordu. Süre 45 sn; kilitleyen "Kilidi aç"la planını geri alır, başka kart seçip yeniden kilitler. İki takım da kilitlediği an draft biter (eskisi gibi): kilit açma bu yüzden kendiliğinden "rakip seçmeden önce" ile sınırlı. Örnek: Mavi Erken baskı'yı kilitler, Kırmızı hâlâ seçiyor; Mavi kilidi açar, Kırmızı'nın tabelasında Mavi "Seçti ✓"den "Seçiyor…"ya döner (hangi plandan döndüğü görünmez), Mavi Ejder & late'i kilitler.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Süre | Domain `DraftTimings` (`DefaultPlan` 45 sn), web `PLAN_SECONDS` | 60 sn uzun bekletirdi (iki taraf hızlı seçince zaten erken biter, süre sadece kararsızı bekler). |
| Kilit açma | `DraftSession.UnlockPlan`, `Lobby.UnlockPlan` (`Once` ile tekrar korumalı), `LobbyCommands`, hub `UnlockPlan(actionId)` | Sadece plan fazında, süre içinde, seçilmişse; yoksa `plan_not_chosen` (yeni hata kodu). `plan_chosen` mesajı "değiştirmek için önce kilidi aç". Hamle kovasından (§8.5). Gizlilik: durumda yine sadece seçti/seçmedi bayrağı. |
| Ekran | `PlanBoard.tsx` | Kilitliyken ana düğmenin yanında "Kilidi aç"; açılınca seçili kart kilitlenen plan olarak kalır. |
| Geliştirme rakibi | `rakip.mjs` | Değişmedi (bir kez seçer). |

**Testler:** Domain 2 yeni (kilit açılınca başka plan, sonuçta son seçim; seçilmemiş / süre dolmuş / draft bitmiş kilit açılamaz) + süre testi 45 sn; Api hub testi (kilitle → aç → rakip "seçiyor"u görür → ikinci açma `plan_not_chosen` → yeniden kilitle), saat testi 46 sn; web 2 yeni (`plan.test.tsx`). Toplam: Domain 158, Api 105, web 74.

### 8.59 Uygulama: ejder takasında bölünme (4-1 / 3-2), kule altını

**Kavram:** kullanıcı notu: ejderi bırakan takım beşi birden üste gidiyor, çoğu zaman bir kule bile alamıyor; bırakmak hiçbir şeye yaramıyor. İstenen: 4-1, 3-2 gibi bölünmeler, iki koridorda kule şansı; ama altın farkı aşırı kapanmasın, bir kule gerçekte ne kadarsa o kadar. Örnek: Kırmızı ejderi bırakır, 4-1'e bölünür: dördü üstte dış kuleyi yıkar (%60), midci ortada dış kuleyi yıkamaz (%20 tutmadı, dalgaları toplar). Takıma 450 altın: üsttekilere 100'er, midciye 50 + 60 farm.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Diziliş | `MatchRun.Decisions.cs` `TradePosts` | Uzak yanda (ejderde üst) ve ortada kule varsa yazı-tura ile 4-1 ya da 3-2 (midci ortada; 3-2'de support da); sadece birinde kule varsa beşi oraya (eski kural); ikisinde de yoksa alacak kule yok. Zar kule akışından ve sadece takas seçildiyse: karardan önceki olaylar etkilenmez, Dengeli×Dengeli parmak izi aynı. Düzen etiketi bölünmüşte `OneFour` (ekran yuva koridorlarından çizer; kuşatmanın "Grup ise grubun koridoru" kuralına girmez). |
| Kule | `PlayTradePush`, `TryGroupPush(group)` | Her grup kendi koridorunda, kendi kişi sayısıyla `TowerChance` (savunan çukurda); kule düşmeyen grup 3 CS. |
| Altın | `MatchRun.Gold.cs` `GiveTowerGold(takers)` | Takasta toplam yine bir kule: herkese 50, yıkan gruba kalan 200 (4-1: 100'er; 3-2 ortada: 100'er; bütün grup: 40'ar). Eskiden 250 koridorun asıl oyuncusuna gidiyordu (gruba değil). |
| Çift ödül | `PlayObjectiveDecision` | Ortadaki grup ejder anına kadar meşgul (`MarkAway`): meşgul değilken anlatıcının koridor fırsatları boş ortayı aynı dakikada ikinci kez ödüllendiriyordu (Split planı %53,7). Bütün takım meşgul sayılınca farmı da kesildi, takas her durumda kötü oldu (Split %44,3): sadece orta. |
| Ölçüm | `DecisionBalance.cs` | `--decisions` raporuna takas başına kule satırı. |

**Ölçüm** (DENGE.md, ejder takasında bölünme): takas başına kule 0,38 → 0,55 (hiç kule %62 → %52, iki kule %0 → %7); karar matrisi ve planlar eskisiyle aynı yerde (Split %51,4).

**Testler:** motor 247 (1 yeni: takas kulesi bir kule altını, defter olaylarla tutarlı; takas testi bölünmüş dizilişe göre: midci ortada, kule grubun koridorunda, en fazla grup sayısı kadar kule).

### 8.60 Uygulama: kule düşünce savaş hattı ilerler (ekran)

**Kavram:** kullanıcı notu: dış kule düşüyor ama şampiyonlar hâlâ iki dış kule arasında oynuyor. Ekranın koridor ön hattı kule başına sabit 0,09 kayıyordu; kule aralığı ~0,16 (yol uzunluğunun payı) olduğu için dış kule düşünce hat yıkılan kulenin bile önünde kalıyordu (üst: kırmızı dış 0,61, hat 0,59). Yeni kural: bir taraf daha çok kule kaybettiyse hat onun yıkılan son kulesiyle ayakta kalan sıradaki kulesi (yoksa nexus önü) arasında; eşitse iki tarafın ayakta kalan ön kulelerinin ortasında. Örnek (üst): başta 0,50; kırmızı dış düşünce 0,69 (dış 0,61 ile iç 0,77 arası); iki taraf da dışını kaybettiyse iki iç kulenin ortası.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Ön hat | `positions.ts` `laneFront` | Kule yerleri gerçek kule noktalarından (`TOWER_S`); üç kulesi düşenin son durağı nexus önü (0,04 / 0,96). Motor değişmedi. |

**Kontrol:** web 75 (1 yeni: dış kule düşünce hat yıkılan kuleyle iç kule arasında, ikisi de kaybedince iç kulelerin ortası, üçü düşünce üs kulesinin ötesi; başlangıç testi gerçek orta noktaya göre). Örnek maçta (fixture) kule düşüşlerinden 30 sn sonra hat: 0,31 (mavi dış 0,39 – iç 0,23 arası) · 0,51 · 0,83 · 0,92; eski kuralla ilki 0,41'di (yıkılan kulenin önü). Gözle denenmedi (sunucu kapalı).

### 8.61 Uygulama: kuşatma tipleri (kapı, bitirme, karşı atak)

**Kavram:** kullanıcı maçlarının analizinde açık kalan "geride olanın dönüş yolu" (DENGE.md, tank sorusu; kullanıcı 2026-11-28: sıradaki iş). Eskiden kapıya dayanan takım tek kuşatmayla maçı bitiriyordu. Artık iki tür var: inhibitörü ayakta olan koridora **kapı kuşatması**, açık inhibitörle **bitirme kuşatması**. Kapıyı kazanan inhibitörü yıkar; savunanı dağıttıysa (en fazla 3'ü ayakta) durmadan Nexus'a yürür, dar kazandıysa maç sürer ve 2 dk sonra bitirmeye gelir. Tutulan kuşatmadan sonra savunan karşı atağa geçebilir. Örnek: Mavi 24:45'te üst inhibitöre gelir, savaşı 1 kill'le kazanır, inhibitör düşer (büyük an: "İNHİBİTÖR DÜŞTÜ"); Kırmızı'nın dördü ayakta, maç sürer. 26:45'te Mavi bitirmeye gelir, Kırmızı tutar ve üçünü indirir: throw, 12 sn sonra Kırmızı mid'de Mavi'nin dış kulesini yıkar.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Tür | `MatchRun.Siege.cs` `PlaySiege`, `HasOpenBase` | Şart, eşik ve ihtimal aynı; tür sadece sonucu değiştirir. Zar sayısı aynı (başarı + kill'ler); kapıdan Nexus'a yürüyüş zar atmaz (ayakta kalan sayısı). |
| Koridor | `SiegeLane(side, finishing)` | Bitirme inhibitörü düşmüş koridordan, kapı inhibitörü ayakta olan (dış + iç yıkık) koridordan; Grup düzeninin koridoru önce (eski kural). |
| Kapı | `GateRunOnMaxDefenders` 3 (§8.65'te 4), `AfterGateCooldownMinutes` 2 | Kapıda inhibitör t + 8 (kule altını, puan yazmaz); arada kule baskısı yıktıysa ikinci kez yıkılmaz (ilk denemede `TowerName(3)` çöküyordu, `Uc_durumlarda_cokmeden_biter` yakaladı). Nexus t + 14. |
| Karşı atak | `ScheduleCounterPush` | Throw'dan 12 sn sonra saldıranlardan en az 2'si ölüyse (savaş sonrası itişin şartı) en çok kulesi kalmış koridorda sıradaki kule. Zar yok. |
| Ekran | `highlights.ts` | Tier 2 kule (inhibitör) büyük an: "İNHİBİTÖR DÜŞTÜ", oyunun inhibitör ikonu. Hareket değişmedi (kuşatma noktası zaten inhibitör kulesinin önü). |

**Ölçüm:** DENGE.md, kuşatma tipleri (8 tur; seçilen: kapıda en fazla 3 ayakta → Nexus, kapıdan sonra 2 dk). 60.000 draft: kuşatmayla biten %49,1 → %45,4, süre 29,6 → 30,1, 15. dk 5.000+ önde %79,0 → %77,4, scale comp kurtarıyor %35,6 → %36,9; planlar %49,2-50,9, karar hücreleri ±1.

**Testler:** motor 249 (yeni: her kuşatma inhibitör / Nexus / throw ile ve aradaki bekleme; Nexus ancak açık inhibitörle ya da dağıtılan savunmayla; karşı atak en az 2 ölü saldıranla; anlatıcı ve kule testleri kuşatmanın kulelerini savaş sonrası sayar), parmak izi yenilendi; web 76 (1 yeni: inhibitör duyurusu). Domain 158, Gateway 51, Api 105; tsc, build, oxlint.

### 8.62 Uygulama: tank ayarı, K10 hafifledi

**Kavram:** kullanıcı: tank / frontline hafif fazla ödüllü (DENGE.md tank sorusu), "hafif kısabilirsin". Frontline'ı eksik takımın takım savaşı cezası −3 → −2,5, rakibin engage'i güçlüyse (en ≥ 4) −4 → −3. Örnek: Mavi'de frontline yok (fl toplamı 1), Kırmızı Leona + Sejuani (en 6): ejder savaşında Mavi'nin d'si eskiden −4, artık −3 (eşit altında %43,4 → %45,0).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Değerler | `TeamRules.cs` K10 sabitleri | 4 değer çifti ölçüldü (DENGE.md); en küçük değişiklikle tank %51,9 → %51,5. |

**Testler:** motor 249 (K10 değer testi yeni değerlerle; parmak izi yenilendi). Ölçüm: DENGE.md, tank ayarı.

### 8.63 Uygulama: Baron'un zamanı rastgele

**Kavram:** kullanıcı fikri (2026-11-28): Baron için "savaş / bırak / beklet" karar anı yerine rastgele zaman. Rakipten 1-2 kişi eksilince bir takım Baron'a başlayabilir, ya da uygun bir dakikada iki takım Baron etrafında savaşır. Baron 20:00'de doğar; 21-25. dakikalarda her dakika başında %30 ihtimalle o dakika iki takım çukura gider (30. sn, öncesinde objektif öncesi yakalama ihtimali); savaş yazılmayan dakikanın 42. saniyesinde (yakalamalar 5-40. sn'de) bir takımın ayakta kalanı rakibinden fazlaysa Baron'a o başlar, rakip eksik kadroyla gelir. 26. dakikada (25:30) hâlâ alınmadıysa savaş kesin. Örnek: 21:12'de Kırmızı'nın Jinx'i yakalanır; 21:42'de log "Mavi sayı üstünlüğüyle Baron'a başladı; Mavi Baron'u aldı".

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Zaman | `MatchRun.Baron.cs` `ScheduleBaron` (dakika döngüsünde `ScheduleObjective`'den önce) | Savaş zarı kendi akışından (`RandomStream.Baron`, yeni): diğer alt sistemlerin zarları kaymaz. Savaş yazılırsa objektif takvimine girer (`_objectiveAt`): yakalanma, gank sıkıştırma, kuşatma, düzen kuralları eskisi gibi. Takvimden sabit `[23] = Baron` kalktı. |
| Sayı üstünlüğü | `PlayBaronOpening` | Zar yok; savaş `PlayObjective(minute, Baron, at: 42. sn, opening)` (yeni isteğe bağlı parametreler: saniye ve log satırının başı). O dakika kuşatma yok (`_baronMinute`). |
| Geç oyun kararı | `ScheduleBaron` | 25. dakikada savaş yazılmaz: 24:30'daki kararla aynı saniyeye düşüyordu, savaş eski düzenle oynanıyordu (arkadan kapatma testi yakaladı). O dakika sadece sayı üstünlüğü bakışı (karardan sonra). |
| Rakipsiz | — | İlk turda 2+ sayı üstünlüğünde rakipsizdi; çıkarıldı (DESIGN §1): rakip her zaman eksik kadroyla gelir. |
| Ölçüm | `BalanceStats`, `BalanceReport` | Rapora iki satır: Baron alınan maç / ortalama dakika; sayı üstünlüğüyle başlanan / Baron'u alan kazanıyor. |
| Ekran | — | Değişmedi: Baron olayı her saniyede aynı şekilde oynanır (çukura yürüyüş olayın saniyesinden). |

**Testler:** motor 250 (yeni: Baron 20:00'den sonra en fazla bir kez, 29. dakikaya kadar süren maçta alınmış, 25. dakikada savaş yok; objektif saniye testi 42. sn'yi tanır; gank ve yakalanma testleri takvimdeki objektiflere bakar), parmak izi yenilendi. Ölçüm: DENGE.md, Baron'un zamanı.

### 8.64 Uygulama: savaş sonrası ve ace kararları (tek taraflı karar)

**Kavram (DESIGN.md §4.10 ②):** sıradaki karar tipleri, "kazanılan savaş sonrası: kovala / objektife dön" ve "ace sonrası: bitir / reset". İkisi de **tek taraflı**: sadece savaşı kazanan seçer; kaybeden "Kararı rakip veriyor…" görür (oynatma iki tarafta da durur). 20. dakikadan sonraki objektif savaşından 12 sn sonra, kaybedenlerin en az 2'si ölüyse (eskiden burada kendiliğinden kule alınıyordu): rakibin en fazla 1'i ayakta ve kapıya dayanılmışsa ace kararı, değilse savaş sonrası kararı. Örnek: 24:30 Baron'unu Mavi kazanır, Kırmızı'nın üçü düşer. 24:42'de Mavi'ye sorulur: Kuleye dön (üst dış kule) ya da Kovala (iki kaçan, 5'e 2: kaçan başına %70). Mavi kovalar; 24:48'de Kırmızı'nın Jinx'i ormanda yakalanır (shutdown 450), Lulu kaçar, kule alınmaz.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kural | `Simulation/MatchRun.FollowUp.cs` | `ScheduleFollowUp` objektif savaşının sonunda (`PlayObjective`, son savaş hariç); 20. dakikadan önce eski `SchedulePostFightPush`. Kovala: zarlar objektif akışından ve sadece kovala seçilince; kill'ler 1,5 sn arayla kendi saniyelerinde, arada ölen olursa düşer. Bitir: `RunSiege` (kuşatma şart ve savaş olarak ikiye ayrıldı, `MatchRun.Siege.cs`). |
| Tek taraflı | `Decisions.cs` (`DecisionPoint.Decider`, `Decisions.IsOneSided`), Domain `PendingDecision(decider)` | Seçmeyenin cevabı baştan varsayılanı (durumda "seçti"); seçmeye kalkarsa `not_your_decision` (yeni hata kodu). Motor seçmeyenin cevabına bakmaz (test: iki farklı cevapta aynı maç). |
| Sözleşme | `DecisionNames`, `MatchReplay` (`DecisionDto.Decider`), web `types.ts` | Yeni türler `chase`, `ace`; seçenekler `chase`, `push`, `finish`, `reset`; belgedeki kararda `decider: "blue" | "red" | null`. |
| Ekran | `DecisionPanel.tsx` | Başlık "Savaş sonrası kararı" / "Rakip dağıldı kararı"; seçmeyende düğmeler kapalı, alt satır "Kararı rakip veriyor…" (seçende "Kararı sen veriyorsun"). Eski belgede `decider` yoksa iki taraflı sayılır. |
| Geliştirme rakibi | `rakip.mjs` | Türe göre seçenekler; tek taraflıda seçmeyen zaten "seçti" görünür, atlar. |
| Ölçüm | `DecisionBalance.cs` | Tek taraflı karar sadece seçenin gözünden, tek sütun. |

**Ölçüm:** DENGE.md, savaş sonrası ve ace kararları (4 tur; seçilen: kovala %40 tabanı, ace = en fazla 1 ayakta, bitirme yürüyüşü 28 sn).

**Testler:** motor 253 (yeni `FollowUpTests`: seçen savaşı kazanan ve diğerinin cevabı önemsiz; kovala kule yerine kaçanları yakalar, kuleye dön kuleyi alır; ace'de bitir yürüyüşten sonra kuşatma. `DecisionTests` yeni türleri tanır); Domain 159 (1 yeni: tek taraflı kararda sadece seçen seçer, süre dolunca varsayılan); Api 105 (hub testi tek taraflı kararda seçmeyenin reddini ve belgedeki seçimi kontrol eder; seed rastgele olduğu için önceki hâli tek taraflı karar çıkan maçta düşerdi); web 76 (panel testi tek taraflı iki görünüm ve ace); Gateway 51; tsc, build, oxlint. Parmak izi yenilendi (karar olayları). **Uçtan uca:** API + gateway yerelde, iki geliştirme rakibi gateway üzerinden bo1 (Split × Hızlı bitir): 6 karar (3 ejder, 1 geç oyun, 2 savaş sonrası; savaş sonrasını sadece kazanan A cevapladı), aynı maç kimliği ve skor, replay'de altı `decision` olayı. Panel tarayıcıda gözle denenmedi.

### 8.65 Uygulama: kapıda 1 ölü yeter (geri dönüş biraz geri)

**Kavram:** §8.61-8.63 birlikte geri dönüşü artırdı; iki ölçü bandın 2-3 puan dışındaydı (DENGE.md, Baron'un zamanı). Kullanıcı "biraz geri al" dedi. Kapı kuşatmasını kazanan artık savunanın en az 1'ini düşürdüyse durmadan Nexus'a yürür (önce en az 2'si). Örnek: Mavi 24:45'te üst inhibitöre gelir, savaşı 1 kill'le kazanır; Kırmızı'nın dördü ayakta. Önce maç sürüyordu, şimdi 24:59'da Nexus düşer. Savaşı kill almadan kazanırsa maç sürer, 2 dk sonra bitirmeye gelir.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Eşik | `MatchRun.Siege.cs` `GateRunOnMaxDefenders` 3 → 4 | DENGE.md kuşatma tipleri turunda düğme olarak not edilmişti; bekleme (2 dk → 1) daha sert. |

**Ölçüm:** DENGE.md, kapıda 1 ölü yeter (scale comp kurtarıyor %37,8 → %36,0, erken comp 35'ten önce bitiriyor %26,7 → %28,9, 15. dk 3.000-4.999 önde %66,1 → %67,0; planlar ve kararlar bantta).

**Testler:** motor 253 (`SiegeTests` kapıdan Nexus'ta en az 1 ölü savunan; parmak izi yenilendi), Domain 159, Api 105, Gateway 51.

### 8.66 Uygulama: statik dosyalara ayrı rate limit kovası

**Kavram:** kullanıcı tünelde "ban / pick'te şampiyon resimleri geç geliyor" dedi. Draft ekranı açılışta ~170 portre ister; gateway'in global sınırı IP başına 10 sn'de 100 istek. 170 portrenin ~62'si 429 alıyordu (tarayıcı gibi aynı anda çeken ölçüm, tünel üzerinden). Statik dosya diskten ve durum tutmaz; API'nin sınırını yemesi yanlıştı. Artık statik dosyalar ayrı kovada (10 sn'de 1.000), API'nin 100'ü aynen. Örnek: oyuncu draft'ı açar, 170 portre statik kovadan 170 jeton harcar; hemen ardından lobi isteği API kovasındaki 100 jetonun tamamını bulur.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kova | `RateLimiting/GatewayRateLimiting.cs` (`StaticTokens` 1.000, `ApiTokens` 100), `WebClient.IsStaticFile` | Statik = GET/HEAD, uzantılı, `/api` ve `/hubs` dışı (istemci yolu tanımının tersi). Bölüm anahtarı `static|<ip>`. Sınırsız değil: dosya isteğiyle gateway'i yormak yine kapalı. |
| Tünelde yavaşlık | — | 429 gidince de 170 portre tünel üzerinden ~30 sn (headless Chrome, h2, hata yok). Docker ağı içinden aynı istekler 0,47 sn: darboğaz quick tunnel / ev bağlantısının yükleme hızı (~100 KB/s ölçüldü), kodumuz değil. Portreler tarayıcıda 1 gün önbellekte: sadece ilk draft yavaş. |

**Testler:** Gateway 52 (yeni: 300 statik istek 429 almaz, ardından 100 API isteği geçer; düzeltme geri alınınca düşer). **Canlı:** tünelde 170 portre: önce 108 × 200 + 62 × 429, sonra 170 × 200.

### 8.67 Uygulama: portreler WebP (kalite 95)

**Kavram:** §8.66'dan sonra da tünelde draft portreleri ilk açılışta ~30 sn sürüyordu (170 × ~28 KB PNG). Portreler aynı boyutta (128×128) WebP kalite 95'e çevrildi: 4,6 MB → 1,1 MB. Kayıplı ama ortalama piksel farkı ~4 / 255; kullanıcı 3 kat büyütülmüş karşılaştırmayı (PNG / kalite 95 / kalite 90) gördü ve "netlik kesin kalmalı" şartıyla kalite 95'i seçti (kayıpsız WebP sadece %23 küçültüyordu).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Üretim | `web/scripts/fetch-champion-icons.mjs` | Data Dragon PNG'si sharp ile `webp({ quality: 95, effort: 6 })` → `{id}.webp`. Mevcut 170 portre aynı ayarla çevrildi, PNG'ler silindi. Splash / hero zaten JPEG, dokunulmadı. |
| Yollar | `ChampionIcon`, `EventLog`, `MapView`, `MatchReport`, `ScoreBand` | `/champions/{id}.webp`. Gateway `.webp`'yi `image/webp` olarak sunar (test). |

**Ölçüm (tünel, headless Chrome, h2, 170 portre aynı anda):** ~30 sn → ~20 sn, hata yok. Süre boyutla orantılı düşmedi: quick tunnel istek başına da yavaş. Docker ağı içinden 0,47 sn. Kalıcı çözüm gerçek sunucu (§8.20); portreler tarayıcıda 1 gün önbellekte.

**Testler:** web 76, tsc, lint, build; Gateway 52 (`WebClientTests` webp ile). **Canlı:** iki geliştirme rakibi tünel üzerinden bo1, maç kaydı ekranında kadro, harita ve log portreleri webp'den geliyor (headless Chrome).

### 8.68 Uygulama: hazır ekranı, lobi + turnuva ağacı

**Kavram:** kullanıcı notu: draft öncesi / maç arası "Hazırım" ekranı çok boştu (tek kart, ekranın üçte ikisi boş). Kullanıcının fikri: solda lobideki oyuncular, sağda turnuva ağacı. Bugün lobi 1v1 tek seri: ağaçta tek kutu (final, iki takım, seri noktaları, galibiyet). İleride 4 kişilik turnuva (4 ayrı takım, eşleşme rastgele, iki yarı final, kazananlar finalde) aynı ağaçla çizilir: yarı finaller iki yanda, final ortada. Örnek: bo3'te 1. maçı izledikten sonra kutuda "Ejderler ●○ 1 / Sen ○○ 0"; seri bitince kazanan şeftali, kaybeden söner.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Model | `web/src/live/bracket.ts` | Turlar → maç kutuları (`BracketRound`, `BracketMatch`: iki takım ya da "belli değil", gereken galibiyet, kazanan). `seriesBracket`: bugünkü lobi = tek tur. Skor görünür skordan (izlenmemiş maç sayılmaz, §8.15). `bracketColumns`: son tur ortada, önceki turların maçlarının ilk yarısı solda, ikinci yarısı sağda (aynalı). |
| Ağaç | `web/src/screens/Bracket.tsx` | Kutuda renk şeridi (bu maçtaki renk), ad (+ "Sen"), seri noktaları (`.pips`), sayı. Yan sütun varsa finale kısa çizgiler. 4 takımlı hâli geçici önizleme sayfasıyla gözle denendi (yarı finaller sürüyor / turnuva bitti), sonra sayfa silindi. |
| Lobi | `LobbyScreen.tsx` `LobbyRoster` | Ad, bağlantı (`SeatPresence`), bu maçtaki renk rozeti, Hazır / Bekliyor. Sınıflar `lobby-*`: `.roster` oynatıcının kadrosunda vardı, çakışıp satırları eziyordu. |
| Düzen | `LobbyScreen.tsx`, `index.css` `.series-board` | Lobi \| ağaç (1 : 2, dar ekranda alt alta), altında Hazırım kartı ve maç listesi. Bu ekranda ayrı seri bandı yok (adlar ve skor ağaç kutusunda); rakip gelmeden önceki davet ekranında bant duruyor. |

**Testler:** web 79 (yeni `bracket.test.tsx`: tek final kutusu ve gizli skor, seri sonu, 4 takımın sütunları ve çizimi); tsc, lint, build. **Gözle:** yerelde bot lobi açtı, headless Chrome misafir olarak katıldı: lobi paneli (Rakip kırmızı Hazır, Sen mavi Bekliyor), final kutusu, Hazırım kartı. 2. maçtan sonraki hâli (maç listesi, dolu noktalar) canlı denenmedi.

### 8.69 Uygulama: turnuva modu (4 kişi, yarı finaller, final)

**Kavram (kullanıcı fikri, 2026-11-29):** 4 kişi, 4 ayrı takım. Açan linki üç kişiye atar; 4. kişi girince kura çekilir, iki yarı final aynı anda oynanır, kazananlar finalde karşılaşır. Yarı final ve final formatı ayrı (ör. bo1 / bo3). Yapı: **her eşleşme sıradan bir 2 kişilik lobi**; turnuva sadece koltukları, kurayı ve ağacı tutar. 1v1 lobiye tek ekleme: turnuvanın açtığı lobide iki oyuncu baştan oturur ve gelmeyen seri başlamadan da 2 dk'da hükmen kaybeder (turnuva takılmaz). Örnek: Ali turnuvayı açar (koltuk 0), Ece, Can, Su linkle girer. Su girince kura: Can - Ali, Su - Ece. Saat tikinde iki lobi açılır; dört oyuncunun sayfası 2 sn içinde ağacı görür, her biri "maçıma gir" der, sıradan lobi bileti alır ve bugünkü draft / maç ekranında oynar. Can ve Su kazanır; ikisi de son maçlarını izleyip "Turnuvaya dön" deyince final lobisine geçer. Ali ve Ece panoda canlı ağacı izler.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Turnuva | `Domain/Tournament.cs` | 4 koltuk (koltuk anahtarının özeti, ad), kura (Fisher-Yates, `IDraftRandom`), eşleşmeler (tur, iki koltuk, format, lobi kodu, lobiden son durum). `Report`: seri bittiyse kazanan; iki yarı final belli olunca final. `Void`: lobisi kazanansız kapandı, kimse tur atlamaz (yarı final böyleyse diğerinin kazananı rakipsiz şampiyon). Kapanış: 30 dk'da dolmazsa, 3 saatte, bitişten 30 dk sonra. |
| Turnuva lobisi | `Lobby.CreateForTournament` | İki oyuncu baştan oturur (davet yok, lobi dolu: dışarıdan katılınamaz). Hükmen sayacı seri başlamadan da işler (`_forfeitBeforeStart`): rakibi bağlıyken 2 dk gelmeyen kaybeder. Gerisi 1v1'in aynısı. |
| Saat | `AdvanceTournaments` (lobi saatinin tikinde, lobilerden sonra) | Lobisi açılmamış eşleşmeye lobi açar (ilk koltuk A, ilk mavi yazı tura; turnuvanın lobileri açanın IP sınırına sayılmaz, turnuva başına 3), açıkların lobisinden durumu alıp bildirir, kapanmış lobiyi `Void`. Turnuva ve lobi kilitleri hiç iç içe alınmaz. |
| Kimlik | `TournamentTicket`, `EnterTournamentMatch` | Token ve hub yok. Oyuncunun kimliği koltuk anahtarı (32 bayt; sunucu SHA-256 özetini tutar, `RejoinSecrets`); tarayıcıda localStorage, 3 saat. "Maçıma gir" anahtarla, eşleşmeyi istemci seçer (yarı finalin son maçını izlerken final açılırsa yarı finalde kalır); sıradan lobi bileti döner (token + lobi koltuk anahtarı). |
| Uç noktalar | `TournamentEndpoints.cs`, gateway yolları | `POST /api/tournaments` (`lobby-create`), `POST …/{code}/join` (`lobby-join`), `GET …/{code}` ve `POST …/{code}/enter` (yeni `tournament` politikası, dakikada 300). Görüntü kodu bilen herkese açık (maç lobilerinin kodları görünmez). Hatalar: `tournament_not_found` 404, `not_in_tournament` 403, `no_match` 409, `too_many_tournaments` 429 (IP başına 2 açık turnuva). |
| Sayfa | `web/src/pages/TournamentPage.tsx`, `live/tournament.ts` | `/t/:code`: koltuğu yoksa "Katıl" (dolu turnuva izlenir). 2 sn'de bir sorar. Oyuncunun eşleşmesi açıksa ve "Turnuvaya dön" demediyse o lobinin `LobbyScreen`'i; değilse pano: 4 koltuk (Elendi / Şampiyon), canlı ağaç ("Hazırlık", "Draft'ta", "Maç oynanıyor", "Bitti"), durum ("Finaldesin!", "Elendin…", "Şampiyon: …"), oynanan maçların linkleri. |
| Maç lobisi | `LobbyScreen` `tournament` girdisi | Hazır ekranında bütün turnuva ağacı (bu eşleşme şeftali çerçeveli, skoru lobinin görünür skorundan: izlenmemiş maç sızmaz), ortada "YF BO3 · Final BO5" (bu serinin formatı finalin altında yanıltıyordu). Seri bitince ve lobi kapanınca "Turnuvaya dön". |
| Ana sayfa | `HomePage.tsx` | Seri / Turnuva anahtarı; turnuvada yarı final ve final formatı ayrı. |
| Geliştirme rakibi | `rakip.mjs` | `--yeni-turnuva bo1 --final bo3` ya da `--turnuva <link>`: ağacı sorar, sırası gelen her eşleşmenin lobisini oynar (lobi oynayan kısım fonksiyona çevrildi), elenince ya da turnuva bitince çıkar. |

**Testler:** Domain 165 (yeni `TournamentTests`: kura, final ve şampiyon, kazanansız yarı final, kapanış, turnuva lobisinde gelmeyenin hükmen kaybı); Api 107 (uçtan uca: kura, eşleşme lobileri, maça girme, hükmen biten yarı finaller ve final, şampiyon, eşleşme seçimi); Gateway 52; Engine 253; web 82 (yeni `tournament.test.ts`: girilecek eşleşme, durum satırı, ağaç); tsc, lint, build. **Uçtan uca:** API + gateway + Vite yerelde, 4 geliştirme rakibi bütün turnuvayı oynadı (yarı finaller 2-0 ve 3-1, final 2-1, şampiyon koltuk 2; ret ve 429 yok). Headless Chrome: izleyici panosu (yarı finaller bitti, final draft'ta), 4. oyuncu olarak maç lobisinin hazır ekranı (turnuva ağacı), ana sayfanın turnuva modu. İlk denemede ağacın ortasında bu serinin formatı finalin altında duruyordu, düzeltildi; turnuva sınırına takılan açılışın mesajı lobi mesajıydı, turnuvaya özel hata eklendi.

**Bilinen:** canlı izleme yok (bekleyen sadece ağacı ve biten maçları görür). Turnuva sayfası yenilenince "Turnuvaya dön" denmiş eşleşmeler sekmede (sessionStorage) hatırlanır; yeni sekmede biten yarı finale bir kez daha girilir, "Turnuvaya dön"le geçilir.

### 8.70 Uygulama: konumlu simülasyon, adım 1: yürüme grafiği (§17.3)

**Kavram:** motor ile ekranın ortak haritası. Motor "X buradan oraya kaç sn'de varır"ı, ekran "hangi çizgiden yürür"ü aynı dosyadan okur (`data/map-graph.json`). Ekran artık kendi A*'ını kurmayacak (adım 4), motor yolu grafikte seçecek (adım 2-3).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Düğümler (39) | `web/scripts/build-map-graph.mjs` (`npm run mapgraph`) | geometry.ts'ten: 2 üs, 18 kule (3 koridor × 2 taraf × 3 kademe; 3. kademe üs kulesi + inhibitör, motordaki gibi), 3 koridor ortası (iki dış kulenin ortası), 12 kamp, 2 nehir noktası, 2 çukur. Duvara düşen nokta duvara en az 2 hücre uzak en yakın hücreye oturur. |
| Kenarlar (267) | aynı | Her düğümden ızgarada en iyi yol (adım bedeli uzunluk × (1 + 1 / duvara uzaklık); ekranın eski 2'si dar orman geçitlerini cezalandırıp yolları koridorlara itiyordu). Yol başka bir düğümün 14 birim yanından geçiyorsa kenar yok (o düğümden geçen iki kenar zaten var). Çizgi RDP (1 birim) ile ayıklanır; süre = çizginin uzunluğu / yürüme hızı. |
| Rakip üs | `baseRegion`, `base` | Üs bölgesi görseldeki üs karesi (mavi x ≤ 165, y ≥ 435; kırmızı aynası). Bölgeden geçen kenar (50 tane) ve bölgedeki düğüm (üs, mid üs kulesi) o tarafın. Kural (motorun yol araması, adım 2): rakip bu düğümden devam edemez, bu kenara giremez; sadece varış (kuşatma). |
| Sağlama | betiğin çıktısı | Grafikte en kısa süre / ızgaradaki doğrudan yolun süresi: ortalama 1,001, en kötü 1,09 (`blue-top-0 → blue-blue`, 13,9 / 12,7 sn). Rakip üs kuralıyla da her takım her düğüme ulaşıyor. Örnekler: mavi top dış kule → ejder 37 sn; kırmızı, bot koridorundan Herald'a 38 sn, bot nehri → mid → üst nehir (teşhisteki mavi üs yolu yok). |
| Biçim | `data/map-graph.json` (147 KB) | `nodes`: id, x, y (harita birimi, 600×600), kind (base / tower / lane / camp / river / pit), side, lane, tier, camp, base. `edges`: a, b, seconds, base?, points. Elle düzenlenmez; görsel ya da geometri değişince yeniden üretilir. |

**Testler:** web 87 (yeni `mapGraph.test.ts`: kenarlar düğümden düğüme ve süre çizgiyle tutarlı, düğümler ve köşeler yürünebilir, rakip üs kuralıyla her yere ulaşım, örnek süreler, kırmızı bot → Herald üsten geçmeden ~38 sn); tsc, lint. **Gözle:** grafik ve dört örnek yol harita üstüne çizildi (headless Chrome).

**Veri:** `data-pipeline/08_positions.py` → `out/positions.json` (§17.2: yürüme süresi → savaşa katılım, kule yanında kim var, rol × faz bölge payı).

### 8.71 Uygulama: konumlu simülasyon, adım 2: motor izi kaydeder, ekran çizer (§17.8-17.9)

**Kavram:** her şampiyonun haritadaki yürüyüşü artık motorda hesaplanır ve replay'e yazılır (iz). Ekran tahmin etmez, izi yürüme grafiğinin kenar çizgileri üstünde çizer. Bu adımda iz **sadece kayıt**: olaylardan çıkar, hiçbir zara ve karara girmez; maç sonuçları bit bit aynı (parmak izi testi değişmedi). Kurallar ekrandan (eski `positions.ts`, `engagement.ts`, `jungle.ts`, `movement.ts`) motora taşındı, hedefler artık grafiğin düğümleri. Ekranın tahmin katmanı bu adımda silindi (plandaki 4. adım öne alındı: ekran onu artık kullanmıyordu).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Grafik motorda | `Engine/Map/MapGraph.cs`, csproj `EmbeddedResource` | `data/map-graph.json` derlemeye gömülü (motor dosya sistemi bilmez). Takım başına iki en kısa yol tablosu: kurallı (rakip üs düğümünden devam yok, rakip üsten geçen kenar yok) ve serbest (hedef rakip üste / inhibitör kulesinde ya da yürüyüş oradan başlıyor: kuşatma ve dönüş). 51 düğüm: §8.70'teki 39'a kule araları eklendi (`{taraf}-{koridor}-f1` dış-iç, `-f2` iç-üs); kule düşünce ön hat oraya kayar (§8.60). |
| İz | `Engine/Movement/TrackStep.cs` (public), `TrackBuilder.cs` | Adım: t0-t1, kenar (from-to), kenar üstünde oran f0-f1; ışınlanma t0 = t1, from = to. Saniye başına hedeften duraklar; olay durağına zamanında varmak için erken çıkılır, yetişemeyen en fazla 2 kat hızlanır (ekranın eski kuralı; 3. adımda kalkar: yetişemeyen savaşa girmez). Yeni durak eskisini keser; kenarın ortasındaysa ileri ya da geri, hangisi kısaysa. |
| Hedefler | `Engine/Movement/Choreography.cs` | Öncelik: ölü → olay (objektif / arkadan kapatma çukurda, kuşatma savunanın o koridordaki inhibitör kulesinde ya da üssünde, gank ve yakalanma koridorun ön hattında ya da kampta, nehir çatışması nehirde, istila kampta, split savunanın sıradaki kulesinde) → recall (periyodik, savaş yaklaşırken basılmaz) → ormancının programı → düzenin koridorunun ön hattı. Ön hat: kule kaybı eşitse koridor ortası, değilse kaybedenin kule arası düğümü (üç kule düştüyse üssü). Ormancı programı eski `jungle.ts`'in aynısı, süreler grafikten. Zar yok (başlangıç tarafı şampiyon adının özetinden). |
| API | `MatchEngine.Tracks(input, events, end)` | Olaylardan iz; `Simulate` / `Play` hesaplamaz (denge aracı 60.000 maçta yavaşlamasın). Replay yazan çağırır. |
| Replay v2 | `Application/Matches/MatchReplay.cs` | `tracks`: şampiyon → `[t0, t1, from, to, f0, f1]` dizileri (t 0,1, f 0,001 hassasiyet). Hem biten maçta (Nexus'a kadar) hem karar beklerken (karar anına kadar). `CurrentVersion` 2. Belge ~100 KB (eskiden ~30 KB). |
| Ekran | `web/src/match/tracks.ts`, `MatchPlayer.tsx` | Yürüyüş kenarın çizgisinde. Düğümde bekleyen üst üste binmesin diye görsel diziliş: takım kendi üssüne doğru, yuvalar yan yana; yerler düğümü düz çizgiyle gören, duvara yakın olmayan noktalardan (kayma duvardan geçmez). Varıştan 1,5 sn sonra yerine kayar, çıkıştan 1,5 sn önce düğüme döner; aradaki düğümlerde kayma yok. Ölü: öldüğü yerde silik (ölüm kill olaylarından). Sürüm 1 (iz yok): harita yok, "eski sürüm" notu ve karne (§17.11 S2). |
| Silinenler | web `positions.ts`, `engagement.ts`, `jungle.ts`, `movement.ts` + testleri; `nav.ts` A* | `nav.ts`'te sadece `walkable` kaldı. Kuralların testleri motora taşındı (`MovementTests`). |
| Docker | Api ve Gateway Dockerfile | İkisi de `data/map-graph.json`'ı kopyalar (motor gömer, istemci paketler). |

**Testler:** Engine 265 (yeni `MovementTests`: grafik gömülü, kırmızı bot → Herald mavi üsten geçmez, kuşatmada rakip üsse girilir, iz kesintisiz ve deterministik, rakip üs kenarı sadece rakip üsse giderken / dönerken, savaşlı objektifte herkes çukurda / rakipsizde sadece alan, ölen yerinde kalır doğunca üste, Grup'ta beşi aynı ön hatta, kuşatmada inhibitör kulesinde, kule düşünce ön hat kule arasına, ormancı ilk turda altı kamp; parmak izi aynı); Api 107 (sürüm 2, 10 iz, üsten başlar); web 70 (yeni `tracks.test.ts`: üsten başlar, ışınlanma yok, duvarda değil, kill anında yan yana, objektifte çukurda ve dizilişte; eski sürümde sadece karne; örnek maç yenilendi, sürüm 2); tsc, lint, build. **Gözle:** iki botla oynanan maç headless Chrome'da zaman çizelgesi atlatılarak: 3:24 koridor evresi, 5:24 ejder, 13:31 Herald, 22:33 kuşatma.

**Başlangıç çizgisi (3. adım için, `MovementTests` ölçümü, 50 maç):** kill anında katil ile kurban aynı düğümde (medyan 0); kulelerin %81'inde yıkıldığı an 80 birim içinde saldıran yok (gerçekte %1, §17.2). Herald'da yetişemeyen üç şampiyon 2 kat hızla tam savaş anında varıyor: 3. adımda bunlar savaşa girmeyecek.

### 8.72 Uygulama: konumlu simülasyon, adım 3: olaylar konumdan doğar (§17.6, §17.12)

**Kavram:** motorun dünyası (`Engine/Movement/World.cs`) simülasyonla aynı zaman sırasında ilerler: her şampiyonun yeri, ne yaptığı (boşta / görev / recall / ölü) ve yürüme süresi bilinir. Alt sistemler görev verir ve sorar; olay yürüyüşün sonunda, oradakilerle olur. İz bu dünyadan çıkar (`Choreography` ve `TrackBuilder` kalktı; `MatchResult.Tracks`, `MatchProgress.Tracks`).

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Dünya | `Movement/World.cs`, `Walker.cs` | Zaman sıralı iç geçişler (görev bitti, doğdu, recall bitti, kamp temizlendi). Boşta olan evine yürür: düzenin koridorunun ön hattı (`FrontNode`: eşitse koridor ortası, değilse kule arası, üç kule düştüyse inhibitör kulesi; üssün içi ev olmaz). Ormancı programı ekrandaki kuralın aynısı, süreler grafikten. Recall: 270 sn'lik pencereler, iki takım aynı takvimle; meşgulken / savaş yaklaşırken 30 sn sonra yeniden (en fazla 3). |
| Savaş çağrısı (S3) | `MatchRun.World.cs` | Objektiften 35 sn önce (takvimden; geç yazılan Baron'da dakika başında, sayı üstünlüğünde 42'de çağrı + 15 sn sonra savaş). Takasa giden takım ve splitçi çağrılmaz; splitçi ve cevap veren kuleye yürür. 25 sn'den geç varacak olan yola çıkmaz (S4, koridorunda kalır). Top laner TP'si (S1): yürüyerek savaşa 10 sn'den geç varacaksa, 4 sn kanal, çukurun nehrine; bekleme 240 sn. |
| Katılım | `NotInFight`, `Arrivals`, `MatchRun.Teamfight.cs` | Savaşa 25 sn içinde varan savaşta (ihtimalde sayılır), kill'lere varınca girer; kill o an varmış kimse yoksa ilk varana ertelenir (en geç +25 sn). Arkadan kapatma: geç gelen, uzak yan koridordaki; savaşın kill'leri onun varışında başlar. Kuşatmaya saldırandan kimse yetişemiyorsa kuşatma yok. |
| Kuşatma | `MatchRun.Siege.cs` | Karar 10. saniyede (şartlar zar atmaz), çağrı, savaş 45'te. Sonraki dakikada objektif varsa kuşatma yok (çağrısı 55. saniyede takımları çukura çekerdi). İnhibitör saldıranlardan biri dibine varınca; kapıdan Nexus'a koşu ancak inhibitör gerçekten düştüyse. |
| Varlık | `IsInLane` (`MatchRun.Towers.cs`) | Yaşıyor, dünyada boşta ve evine en fazla 3 sn (~40 birim); ormancı boştaysa ormanında. Savaştan dönen, yeni doğan, recall'dan gelen koridorunda değil. `MarkAway` sadece eski takas kuralında kaldı. |
| Kule | `TakeTowerOnFoot` | Bütün kule yolları (anlatıcı fırsatı, poke, savaş sonrası, takas, split, karşı atak, kuşatma inhibitörü) yürüyerek: alanlar kuleye yürür, kule biri gerçekten dibine vardığında düşer (yolda ölen ya da çağrıyla yön değiştiren sayılmaz; kimse varmazsa düşmez). Kule altınının kuralı aynı (yürüyenler ≠ altının "yıkan grubu"). |
| Gank | `MatchRun.Jungle.cs` | Ormancı karar anında yürür (zarlar o an), kill varışta. Kurban o an koridorunda değilse (düzen değişti, öldü, recall, savaşa gitti) gank sessizce boşa gider. Support ormancıdan en fazla 3 sn sonra varırsa gank'ta. |
| Nehir, yakalanma, istila, kovalama | ilgili dosyalar | Nehre ancak 20 sn yakınındaki boştakiler gelir, son gelen varınca çözülür. Yakalanma ve istila buluşmada (`Gather`), olayın `Lead`'i gerçek yürüme. Objektif öncesi pusu çukura yürüyenler arasından, savaştan önce buluşamazsa yok; avcı pusudan sonra çukura devam eder. Kovalama: kaçanlar kendi ormanlarına, kovalayanlar peşinden. |
| Zamanlama | `AtAnyTime` | Dakikayı aşan iş (yürüyüşün sonu) bir sonraki dakikaya taşınır; taşıma kararı döngünün işlediği dakikaya göre (işin kendi dakikasına göre değil: yoksa sonraki dakikanın çağrısından önce çalışıp eski dünyayı görüyordu). |

**Bulunan ve düzeltilen hatalar (testlerle):** kule yürüyenlerine altın da veriliyordu (bot kulesi 400 → 450); üç kulesi düşen koridorda ev rakibin üssüydü (şampiyon fıskiyede bekliyordu); 8 sn'lik "evinde" toleransı nehirdekini koridorda sayıyordu; kuleye ilk varan yolda ölünce / çağrıyla dönünce kule kimsesiz düşüyordu; kill ertelemesi yanlış tarafı bekliyordu; recall takviminin ejder ritmine denk gelmesi bir tarafı sistematik olarak bir recall eksik bırakıyordu (ayna maçta mavi top 14. dk'da 6 CS önde → 3).

**Testler:** Engine 264 (yeni / yeniden yazılan: dünyanın kuralları, kule yanında saldıran varken düşer, anlatıcı ve sürpriz izle koridorda, savaş kill'leri varışa göre; zamanlama testleri karar anına göre; parmak izi yenilendi); Api 107; web 70 (yeni örnek maç bu motordan; TP ışınlanması izinli; savaş kill'lerinde katil ve kurban çukurda); tsc, lint.

**Ölçüm:** DENGE.md "Konumlu simülasyon (adım 3)". Genel tablo eskisine yakın; erken comp zayıfladı (denge turu açık, kullanıcıyla).

### 8.73 Uygulama: erken comp denge turu (konumlu simülasyon, DENGE.md)

**Kavram:** konumlu dünyada (§8.72) erken comp zayıfladı (%47,3 → %42,9). Teşhis iki şey gösterdi: önü daha az açıyor (gank'lar kayboluyor, CS ve kule eski "hep orada" dünyasının sabitleriyle kalmıştı) ve öne geçince kuşatmaya daha seyrek gelebiliyor (kule az, objektif engeli). Paket önce kaynakları düzeltir (gank, farm, kule, objektif engeli), sonra iki küçük ayar (savunma avantajı, eşik eğimi). Kullanıcı kararları: A (ormancı kollar), E, F, paketin bitmesi; farm, kule ve erken kuşatma teşhisle eklendi.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Ormancı fırsat kollar | `MatchRun.Jungle.cs` (`RetryGank`, `GankRetries` 2, `GankRetrySeconds` 15) | Gank başlarken ormancı müsait değilse ya da koridorda kurban yoksa, ya da varışta kurban gitmişse 15 sn sonra yeniden bakar; atan taraf aynı, koridor yeniden zarla (zar ormancı akışından). Objektif çağrısı ormancıyı görevde tuttuğu için kollama kendiliğinden biter; "kurban çağrıya gidince ormancı da gider" zaten `Muster`'da (görevdeki ormancıyı da çağırır). `ResolveGank` gank olmadıysa `false` döner. Örnek: gank 6:20, mid recall'dan dönüyor → 6:35 yeniden: bot'ta adc koridorunda, gank bot'a. |
| Farm | `MatchRun.Farm.cs` `NormalFarmRate` 0,7 → 0,95 | Dilimde koridorda olmayan CS kesmez; konumlu dünyada yolda / recall'da / çağrıdaki dilimler gidiyor. 14. dk CS 73 → 98 (gerçek 111, eski motor 102). |
| Kule baskısı | `MatchRun.Towers.cs` boş koridor 0,2 → 0,25, sayı üstünlüğü 0,1 → 0,15 (tavan 0,4 → 0,5) | Kişi sayısı artık fiziksel varlıkla: sayı üstünlüğü seyrekleşmişti. 20'den önce düşen kule (10.000 draft) 76.600 → 82.200 (eski motor 86.500). Not: sabitlerin üstündeki yorumdaki yüzdeler (%35, %20...) daha eski bir tura ait, bu adımda dokunulmadı. |
| Erken kuşatma | `MatchRun.Siege.cs` `ScheduleSiege`, `EarlySiegeCallSecond` 1, `EarlySiegeSecond` 36 | Sonraki dakikada objektif varsa kuşatma yasak değil, erken: çağrı 1., savaş 36. sn; inhibitör ~44, Nexus koşusu 50, objektifin çağrısı 55. `PlaySiege` savaş anını parametre alır. |
| Savunma avantajı | `SiegeDefenseBonus` 3 → 2 | E. Etki küçük (+0,2 puan); 0'da bile +0,8: kuşatmayı kazanmak darboğaz değil. Yön doğru, diğerlerini bozmuyor. |
| Eşik eğimi | `SiegeEarlyLeadPerMinute` 750 → 400 | F. 16. dk 7.000 → 5.600, 19. dk 4.750 → 4.400, 20'den sonra 4.000 aynı. Faz D'de (500) etkisizdi: o zaman kule şartı bağlayıcıydı. Şimdi +0,4 puan, bitişler 17-20'ye de yayıldı. |

**Teşhis yöntemi:** ölçüm kodu geçici (repoya girmedi): denge aracına erken comp kırılımı (15. dk farkı, koridor kill'i, kuşatma girişi, bitiş türü, 15. dk fark dilimine göre kazanma), motora sayaçlar (gank'ın düştüğü yer ve neden, kuşatma şartları dakika dakika, kulelerin kaynağı, kuşatmanın akışı). Eski motor (`7069934`, konumdan önce) git worktree'de aynı sayaçlarla. Ders: 10.000 draft'ta erken comp hata payı ±2,6; karar 60.000 draft'la.

**Testler:** Engine 264 (güncellenen: parmak izi yenilendi; eşik ve kule ihtimali tabloları yeni değerlerle; `Olu_cs_kesemez` dilim tavanı 1,4 × 1,25 → 1,9 × 1,25; ezilen ormancının önde olma eşiği %80 → %70 (güçlü ormancı daha çok kollar, o sürede kamp kesmez; 500 maçta ~%75); gank penceresi testi kollamaya göre yeniden yazıldı (karar anı pencerede ya da en geç pencere sonu + 130 sn, maç başı en fazla pencere sayısı kadar gank, kollama gerçekten oluyor); Erken baskı: plansız takımın 8. / 11. dk gank'ı 0 yerine maç başı < 0,1 (önceki pencereden kollanan); range testi kuralın etkisini "range'li − melee'li" farkıyla ölçer (> 7; 15,3 − 4,2), melee aynada taraf farkı < 5 (bugün 4,2, DENGE.md'de izleniyor); kuşatma testleri 36. sn'deki erken kuşatmayı da sayar (`TestEvents.IsSiegeFight`), yeni şart: erken kuşatmanın sonraki dakikasında objektif var ya da maç orada bitti). Api 107, Domain 165, Gateway 52, web 70.

**Ölçüm:** DENGE.md "Erken comp denge turu". Erken comp %42,9 → %44,4, 35'ten önce %22,4 → %27,0, ezilen scale comp %40,4 → %38,7; eski motorun %47,3 / %28,9'u tutturulamadı, kalan fark izlemede.

### 8.74 Uygulama: kule kuralı, ayaktaki rakip kule geçiş yolu değil (§17.3)

**Kavram:** rakip üs kuralı (§8.71) yolları rakip üsten geçirmiyordu, ama yol tabloları maç başında bir kez hesaplanıyordu ve kuleleri bilmiyordu. Şampiyon rakibin ayaktaki kulesinin dibinden ya da menzilinden geçip arkasındaki kampa gidebiliyordu (örnek: mavi mid'den kırmızı kurtlara kırmızı mid dış kulesinin dibinden). Kullanıcı isteği (2026-12-09): "yıkılmamış kuleleri yok sayma olmasın". Kural üs kuralının benzeri: ayaktaki rakip kuleye varılabilir (saldırı), oradan devam edilmez; menzilinden geçen kenar kapalı. Kule düşünce yol açılır. Grafiğe yeni kenar gerekmedi: ormanlara nehirden girişler zaten vardı, kule dibindeki yol sadece daha kısaydı.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Menzil | `web/scripts/build-map-graph.mjs` → `data/map-graph.json` kenarın `towers` alanı | Kenarın ızgara yolu, uçlarında olmayan bir kuleye 750 oyun birimi (≈ 30 harita birimi, oyundaki kule menzili) yakın geçiyorsa. 301 kenarın 34'ü; çoğu kendi üssünün içinde, rakibi ilgilendirenler mid dış kuleleri çevresinde (`bot-center → red-mid-f1`, `red-mid-f1 → pit-dragon`, `top-center → blue-mid-f1`). Grafiğin geri kalanı bayt bayt aynı. |
| Tablolar | `Engine/Map/MapGraph.cs` | Anahtar: taraf, serbest mi (üs kuralı), rakibin ayaktaki kuleleri (9 bitlik maske, bit = koridor × 3 + kademe). İlk sorulduğunda hesaplanır, saklanır (`ConcurrentDictionary`: denge aracı paralel). Kural iki tabloda da (kuşatmada da). Kuralla yol yoksa kulesiz tabloya düşülür: grafikte bütün kuleler ayaktayken böyle çift yok (test). `Seconds` / `Route`'un `standing` parametresi verilmezse `NoTowers` (eski tablo). |
| Yürüyüş | `Walker`, `World`, `MatchRun.StandingEnemyTowers` | Yol yürüyüşün başladığı andaki kulelere göre; kule yürüyüş sürerken düşse de yol değişmez (sonraki yürüyüşte açılır). TP'nin hesabı da kuralla. |
| Kuşatmanın koridoru | `MatchRun.Siege.cs` `_siegeLanes`, `IsSiegeLane` | Ortaya çıkan eski açık: çağrı (savaştan 35 sn önce) koridoru seçip takımı o kapıya yürütüyordu, kuşatma anında koridor yeniden seçiliyordu. Arada geç oyun kararı (24:30) düzeni değiştirince takım bot kapısında toplanıp mid'e kuşatma yazılıyordu; inhibitöre yürüyüş 55. saniyedeki objektif çağrısına takılıp inhibitör düşmüyordu (yollar değişince seed 438'de çıktı, `SiegeTests`). Artık kuşatma, hâlâ uygunsa çağrıdaki koridordan. |

**Ölçüm (100 maç, kural kapalı / açık):** yürüme adımlarının 2.499'u (%2,6) ayaktaki rakip kulenin içinden ya da menzilinden geçiyordu → menzilden 0; içinden görünen 52 adımın hepsi kuleye varış anına denk gelen yeni emir (kuleden dönüş, izinli).

**Testler:** Engine 268 (yeni: kule dibinden geçilmez, düşünce yol açılır; kuleye saldırı için varılır; bütün kuleler ayaktayken 2 × 2.550 çiftin hiçbirinde kuleden geçiş yok; 30 maçta menzilden geçen adım 0; `NewWorld` bütün kuleler ayakta; parmak izi yenilendi); Api 107, Domain 165, Gateway 52, web 70; tsc, lint.

**Denge:** DENGE.md "Kule kuralı": bütün ölçümler hata payı içinde (erken comp %44,4 → %44,5, 15. dk 5.000+ önde %78,1 aynı); ayar gerekmedi.

### 8.75 Uygulama: Pick turu, objektif öncesi pusu kurbanın yolunda (§16.9, DENGE.md)

**Kavram:** Pick comp'un gerçek yolu "objektiften önce birini yakala, 5'e 4 savaş" (faz H3). Konumlu simülasyonda (§8.72) pusu, buluşmayı da şart koşmaya başladı: avcı ve kurban savaştan en az 2 sn önce aynı yerde olmalı. Pusu yeri ise avcının kendi ormanındaki bir kamptı. Kurban çukura giderken oradan geçmiyordu, bu yüzden zarı tutan pusuların %75'i buluşamıyordu ve Pick %47,5'te kaldı. Çözüm: pusu kurbanın çukura giden yolunda kurulur.

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Yer | `MatchRun.Pick.cs` `PlayPreObjectiveCatch`, `IsAmbushSpot`, `SpotOf`, `PlaceOf` | 1) Kurbanın yolundaki ara duraklar (nehir, kamp, koridor): avcının kurbandan önce varabildiği ilk durak, avcı orada bekler. Üsler, çukurun kendisi ve kurbanın kendi kuleleri (kule altı) durak değil. 2) Yoksa çukurun başı: ikisi de çağrıyla oraya yürüyor, pusu ikisi de varınca (gerçekte pick'lerin çoğu burada, çalıya göz atarken). Grafikte çoğu koridordan çukura giden yol tek kenar olduğu için pusuların çoğu çukurun başında. Örnek: Kırmızı adc bot'tan ejdere yürüyor, bot nehrine 12:11'de varacak; Mavi'nin Elise'i oraya 12:06'da varır ve bekler: adc 12:11'de nehirde yakalanır. |
| Zaman | `PreCatchMinLead` / `PreCatchMaxLead` 8-25 → 24-30 sn | Karar çağrıdan (savaştan 35 sn önce) hemen sonra, yürüyüşün başında: kurbanın yolunun büyük kısmı önde. 8-25'te kurban çoğu zaman çukura varmış oluyordu. |
| Varış anında yoklama | `AtAnyTime` içinde, `AmbushPresenceSeconds` 1 | Arada planlar değişebilir (biri ölür, kurban başka yere çağrılır): buluşma anında ikisi de durağa en fazla 1 sn uzakta değilse pusu yok. |
| Kurbanın yolu | `World.Upcoming` | Kişinin planında vardığı düğümler ve varış anları, sırayla. Planlar değişebildiği için soran varışta yeniden bakar (yukarıdaki yoklama). |
| Olayın yeri | `CatchEvent` | Koridor düğümü → koridor, kamp → o takımın ormanı (istila kamplarından biriyse kampıyla), nehir ve çukur → yer alanları boş. Log: "Ejder öncesi pusu: Jinx alt nehirde / çukurun başında yakalandı, kill Blitzcrank aldı". |

**Kararlar:** kural ve değerler Claude kararı (2026-12-09); kullanıcı ölçümü gördü ve turu kapattı (2026-12-12).

**Bağımlılık (aynı gün, motorla ilgisiz):** NuGet, `Microsoft.Bcl.Cryptography` 10.0.2 (JWT kütüphanesi `Microsoft.IdentityModel.Tokens` 8.19.2 üzerinden dolaylı) için yüksek önemli açık bildirdi (GHSA-jhxf-6qff-p2jg). `TreatWarningsAsErrors` olduğu için restore düşüyordu (API, gateway, denge aracı, CI, Docker). `Directory.Packages.props`: `CentralPackageTransitivePinningEnabled` + `Microsoft.Bcl.Cryptography` 10.0.16 (10.0.14 da etkileniyordu). Dolaylı sabitleme sadece listede sürümü yazılı paketlere uygulanır. Kullanıcı onaylı.

**Testler:** Engine 269 (yeni: pusu anında avcı ile kurban izde aynı yerde; 300 maçta pusuların çoğu kill'e döner (eskiden ~%25); objektif öncesi kill savaştan 2-30 sn önce; sıradan yakalanma testleri pusuyu ayırır (`TestEvents.IsAmbush`); parmak izi yenilendi); Api 107, Domain 165, Gateway 52, web 70.

**Denge:** DENGE.md "Pick turu": Pick %47,5 → %49,4 (bantta); erken comp %44,5 → %45,9, %45 çizgisinin üstünde (veriye bakma gerekmedi); diğerleri hata payında.

### 8.76 Uygulama: şampiyon kenarları (veri, DENGE.md)

**Kavram:** Pick turundan sonra kenarda kalan şampiyonlar faz H yöntemiyle ele alındı: oyun bilgisine dayanan tek değişiklik, geçici havuzda 60.000 draft, onaydan sonra `data/champions.json`. Kod değişmedi.

| Şampiyon | Değişiklik | Karar |
|---|---|---|
| Elise, Nidalee | `e` 9 → 8, `l` 3 → 5 | Kullanıcının teşhisi ve iki senaryosu (A: sadece `l` 3 → 4); sonuçlar hata payında aynı, kullanıcı B'yi seçti |
| Sejuani | `pick` 2 → 1 | Claude önerisi, kullanıcı onayladı |
| Alistar | `dis` 2 → 1 | " |
| Ryze | `en` 0 → 1 | " |
| Shaco | `dis` 0 → 1 | " |
| Lucian | `l` 5 → 6 | " |

**Testler:** Engine 269, Domain 165, Api 107, Gateway 52, web 70 (parmak izi test takımlarıyla, veriye bağlı değil: değişmedi).

**Denge:** DENGE.md "Şampiyon kenarları": Pyke ve Draven (bilinçli) dışında bütün şampiyonlar %46,0-54,6; genel tablo aynı.

### 8.77 Uygulama: koridor eşleşmesi, K1 artık counter (DENGE.md "Koridor eşleşmesi", §16.8)

**Kavram:** "Draft'ın ağırlığı" ölçümünün ilk adımı: counter → koridor → altın → takım zincirinin başı. Eskiden koridoru sınıf tahmini itiyordu (K1 range, K3 suikastçı, K4 bot engage), etkisi küçük ve çoğu zaman yanlış yöndeydi (K1 tutan taraf maçı %48,5 kazanıyordu). Artık gerçek counter verisi var: koridorda iki şampiyon tabloda eşleşiyorsa counter olan taraf lane fazı boyunca (dk < 14) her dakika Δ'ya itiş alır. Kademe: counter +0,4/dk, sert counter +0,8/dk. Bot'ta adc-adc ve destek-destek ayrı bakılır, toplanır. K2 (tank tamponu) aynen; K3 ve K4 kalktı (kullanıcı kararı). Ormancı eşleşmesi sonra.

**Veri hattı:**
- `data-pipeline/09_counters.py`: counterstats.net'ten şampiyon başına bir sayfa (robots.txt izin veriyor; dürüst User-Agent, istekler arası 3 sn, sayfalar `raw/counters/`'da önbellekte, repoya girmez). Sayfadaki koridor bölümleri ve "Counter Rating" (kazanma oranıyla doğrusal, 6,0 = %55) okunur → `out/counters-<yama>.json` (16.24: 7.552 satır).
- `data-pipeline/10_matchups.py`: bütün `counters-*.json` anlık görüntülerinin ortalaması (meta: ara sıra yenile, ortalama zamanla yumuşar). Şampiyonun genel gücü çıkarılır: etki = m − (0,5 + taban_Y − taban_X), iki sayfanın ortalaması. |etki| ≥ 5 puan → sert counter (2), ≥ 2,5 → counter (1). Sadece havuzdaki id'ler. → `data/matchups.json` (satır başı bir eşleşme).
- Sonuç (16.24): top 323 + 121 sert, mid 195 + 51, adc 45 + 11, destek 138 + 26.
- Yenileme: `raw/counters/` silinir, `09` sonra `10` koşulur; eski anlık görüntüler `out/`'ta kalırsa ortalamaya girer.

**Motor:**
- `Matchups.cs` (public, değer nesnesi gibi): `Matchup(rol, kazanan, kaybeden, kademe)`; iki yönde sözlük (+kademe / −kademe). Doğrular: rol, kademe 1-2, kendine eşleşme yok, aynı ikili iki kez yok. `Matchups.None` boş tablo.
- `MatchEngine.CreateSimulator(Matchups? matchups = null)`: tablo motora dışarıdan verilir (Engine dosya okumaz). Tablosuz motor eski K1/K3/K4'süz hâliyle koşar; test takımları ve parmak izi böyle.
- `LaneRules.Effects(lane, blue, red, minute, matchups)`: K1 tablodan; karne metni "Counter: X > Y" / "Sert counter: X > Y". K3 ve K4 kodu ve range kodu silindi.

**Altyapı:** `Infrastructure/Champions/MatchupFile.cs`: `Parse(Stream)` (bilinmeyen koridor, bozuk satır, geçersiz kademe → `InvalidDataException`), `LoadEmbedded()` (gömülü kaynak `matchups.json`). API `Program.cs` simülatörü tabloyla kurar; Dockerfile `data/matchups.json`'u kopyalar. Denge aracı: `--matchups yol|none` (varsayılan çıktı klasöründeki `matchups.json`); `PoolCheck`'teki K3 suikastçı uyarısı kalktı.

**Testler:** `LaneRulesTests` yeniden yazıldı (kademe değerleri, lane fazı sonu, nötr / başka koridor / boş tablo, bot'ta adc + destek ayrı, karne kaynağı ve metni, tablonun iki yönü ve doğrulaması, maçta CS farkına dönüşmesi). `DraftReportTests`: range testi counter testi oldu (Top b0 > r0 sert: K1 Mavi, 13 dk, ~510 altın). `MatchupFileTests` (Api): ayrıştırma, bozuk dosyalar, gömülü id'lerin hepsi havuzda, > 500 eşleşme. Mimari testi: `Matchup`, `Matchups` dışa açık. Parmak izi yenilendi (K3/K4 kalktı). Engine 263, Domain 165, Api 114, Gateway 52.

**Denge:** DENGE.md "Koridor eşleşmesi".

### 8.78 Uygulama: takım savaşı kuralları ×1,5 + denge turu (draft'ın ağırlığı 2-3. adım, DENGE.md, §16.8)

**Kavram:** takım savaşında kuralların (K5-K14) toplamı savaşın d'sine eklenir, bölen 15. Kural farkı 4 sadece %56 kazandırıyordu: draft'ın kimliği (engage, koruma, frontline...) savaşta az hissediliyordu. Kuralları tek tek kurcalamak yerine tek düğme: takım savaşında bütün kural etkileri ve toplam tavan aynı oranla büyür; kuralların birbirine oranı (faz D dengesi) aynı kalır. Çatışma (K7) ve gank ölçeklenmez (Pick turu yeni oturdu, çatışmanın böleni 6 zaten dik).

**Kod:**
- `TeamRules.FightRuleScale = 1.5`; `Effects(..., double scale = FightRuleScale)` takım savaşı etkilerini ölçekler (çatışmayı değil); `CappedTotal` tavanı ±8 × 1,5 = ±12.
- Döküm (`ScoreCategory.Synergy`, denge aracının "kural farkı" ekseni) ölçeksiz (`scale: 1`): eksen draft'ın kendisi, ağırlıktan bağımsız; senaryolar aynı eksende kıyaslanır.
- Denge turu (aynı adım): K5 engage tavanı 4 → 3; K10 frontline eksik −2,5 / −3 → −1,5 / −2. Sebep: ölçek büyüyünce engage tank'lar (hem K5 hem K10 ödülü) bant dışına çıktı (Alistar %57,9), `fl` 0 ormancılar alta düştü (Akshan, Viego, Graves %44).

**Testler:** `TeamRulesTests` kuralların ölçeksiz değerlerine bakar (`scale: 1`), K5 / K10 / tavan beklentileri yeni değerlerde; yeni test: takım savaşında her kural × 1,5, çatışma aynı. Parmak izi yenilendi. Engine 264, Domain 165, Api 114, Gateway 52.

**Denge:** DENGE.md "Takım savaşı kuralları".

### 8.79 Uygulama: ölçek sonrası kenarlar (veri, DENGE.md)

**Kavram:** takım savaşı ölçeğinden (§8.78) sonra hata payıyla bile bant dışında kalan Alistar ve sürekli altta kalan Akshan, faz H yöntemiyle: tek değişiklik, geçici havuzda 60.000 draft, onaydan sonra `data/champions.json`. Kod değişmedi. Gürültü sınırındakilere (Seraphine, Lissandra, Orianna, Hwei, Galio, Zilean %55,1-55,8; Graves %44,8) dokunulmadı.

| Şampiyon | Değişiklik | Sebep |
|---|---|---|
| Alistar | `peel` 3 → 2 | Tek başına takımın peel'ini 3 yapıp K9'u açıyordu; üstüne K5, K10 ve engage / dive silme. Asıl işi engage (Leona, Nautilus da peel 3 değil). %56,4 → %54,0 |
| Akshan | `m` 7 → 8 | Takım savaşı etiketi yok (`en`, `fl`, `aoe` 0); ölçek büyüyünce daha çok acıdı. Değeri orta oyun çatışmasında. %44,6 → %45,9 (`pick` 3 denendi: %45,2) |

Senaryolar Claude önerisi, kullanıcı K1'i onayladı (2026-12-13).

**Testler:** Engine 264, Domain 165, Api 114, Gateway 52, web 70 (parmak izi test takımlarıyla, veriye bağlı değil).

**Denge:** DENGE.md "Ölçek sonrası kenarlar".

### 8.80 Uygulama: ormancı eşleşmesi (K1 orman, §16.8, DENGE.md "Ormancı eşleşmesi")

**Kavram:** ormancının koridoru yok; counter'ı erken düelloda, istilada ve tempoda hissedilir. Motorda ormancının kolları: orman akışı (`_jungleDelta`, koridorun yarı ağırlığında: güç 0,05, gürültü 0,3), istila, gank tarafı. Counter ilk ikisine bağlandı; gank tarafı aynı (kapsam küçük kalsın).

**Veri:** `10_matchups.py` artık `jg`'yi de yazar (veri 09'da zaten çekilmişti: 2.040 orman satırı). Orman: 245 counter + 49 sert counter; diğer koridorlar değişmedi. `MatchupFile` `jg` → `ChampionRole.Jungle`.

**Motor:**
- `LaneRules.JungleEffects`: lane fazında (dk < 14) orman akışına counter +0,2/dk, sert counter +0,4/dk (koridorun yarısı). Karne metni "Orman counter'ı: X > Y" / "Sert orman counter'ı: X > Y".
- İstila (`MatchRun.Invade.cs`): kim girer → güç farkı + kademe × 1 (bölen 4: sert counter ~%62); istila çatışması → d + kademe × 1,5 (bölen 6: ~+%12). Karnede orman satırı sadece farmdan.
- Karne: yeni `RuleContext.Jungle` (replay'de `jungle`); etkisi koridorlar gibi farm altını (`IsLane` artık ormanı da sayar; önce olay başına bölünüp ~25 altın görünüyordu, testte yakalandı). Farm raporu koridorla ortak (`ReportFarmRules`).
- Tablosuz motor bit bit aynı (kademe 0'da hiçbir şey eklenmez): parmak izi değişmedi.
- Denge aracı: "K1 orman" ayrı satır, altınla.

**Testler:** `LaneRulesTests`: orman counter'ı kademe değerleri, lane fazı sonu, koridorda geçmez, tablosuz etki yok; maçta sert orman counter'ı 14. dk ~16 CS ve karnede K1 orman 13 dk ~330 altın. `MatchupFileTests`: `jg` okunur, bilinmeyen koridor (`bot`) reddedilir. Engine 268, Domain 165, Api 114, Gateway 52.

**Denge:** DENGE.md "Ormancı eşleşmesi".

### 8.81 Uygulama: koridoru kazanan kuleye basar + orman counter'ı 0,3 / 0,6 + Erken baskı (DENGE.md)

**Kavram:** koridoru kazanan zaten minyon çalıyordu (Δ → farm, `SplitCs`) ve anlatıcı bütçesinden kill / plaka alıyordu; 14. dk'dan sonra kule ise sadece kişi sayısına bakıyordu: eşit sayıda önde olanın kuleye şansı yoktu. Eksik halka eklendi: altında önde olan kuleye de basar → kule altını → kuşatma şartı (bir koridorda iki kule) daha erken. Kullanıcı: "bu sadece erken comp için değil, oyun için böyle".

**Motor:**
- `MatchRun.LaneLeadTowerChance(ours, theirs, tier, goldLeadPerPlayer)`: savunan karşıdayken (eşit ya da üstün sayı) koridordakilerin kişi başı altın farkı 500+ → +%10, 1.500+ → +%20, `TierFactor` ile azalır; boş koridorda, azınlıkta ek yok. `TryLaneTower` bunu `TowerChance`'a ekler. Eşitlikte düşen kulenin metni "baskıyla".
- Örnek: 16. dk Renekton 1'e 1 Kayle'dan 1.600 önde → dış kule %20 (önce %0).
- İlk değerler (1.000 / 2.000 → %5 / %10) maç başı 0,07 kule getiriyordu (teşhis: bakışların %60'ında koridorda taraf yok); seçilen değerlerle 0,3.
- `LaneRules`: `JungleCounterBonus` 0,2 → 0,3, `JungleHardCounterBonus` 0,4 → 0,6 (koridorun 3/4'ü).
- `Tactics` Erken baskı: `LaneGain` 0,15 → 0,25, `LaneGainUntil` 14 → 15.

**Testler:** `TowerTests.Koridor_farki_kule_ihtimaline_eklenir` (9 durum); `LaneRulesTests` orman değerleri; parmak izi yenilendi. Engine 277, Domain 165, Api 114, Gateway 52.

**Denge:** DENGE.md "Koridoru kazanan kuleye basar". Erken comp %46,6 → %47,5, 35'ten önce %28,9 → %30,3 ✓, ezilen scale comp %37,3 → %35,1, K1 orman %50,9 → %51,3, Erken baskı %49,5 → %51,0. Açık: Split planı %55 baskın (bu değişiklikten değil).

### 8.82 Uygulama: ejder yığını + ruh 3 (§16.5 buff'lar, DENGE.md "Ejder yığını")

**Kavram:** gerçek oyunda her ejder kalıcı bir buff verir; motorda bir ejder sadece 200 takım altını ve ruh sayacıydı. Ejder kararında takas eden ejderi bırakıp kule alıyordu (450 altın): kule her durumda ejderden değerliydi, takas baskındı (başa baş %51,0 / %49,0). Kullanıcı: ejderler ve ruh güçlensin, gerçek oyundaki gibi yığılsın.

**Motor** (`MatchRun.Objectives.cs`, `FightContext`):
- `DragonStackBonus = 0,5`: alınan her ejder o takımın bütün takım savaşlarında (objektif, kuşatma, son savaş) d +0,5, maç boyu; ruhtan sonra da kalır, Elder sayılmaz. Fark olarak girer: `0,5 × (Mavi ejder − Kırmızı ejder)`.
- `SoulFightBonus` 2 → 3: ruhu alan 4 yığınla birlikte +5 (rakip 2 ejder aldıysa net +4).
- Örnek: Mavi 3 ejder, Kırmızı 1 → Mavi'ye d +1, başa baş savaşta ~+1,5 puan (bölen 15).
- Çatışmalara (yakalanma, gank, istila) girmez; sadece takım savaşı.

**Testler:** parmak izi (`BalancedPlanFingerprintTests`) yenilendi; yeni test yok. Engine 277, Domain 165, Api 114, Gateway 52.

**Denge** (10.000 draft, aynı seed, önce → sonra; DENGE.md "Ejder yığını"): ejder kararı başa baş savaş / takas %49,0 / %51,0 → %50,5 / %49,5 (takas baskınlığı kalktı), geride takas hâlâ biraz iyi (%32,6 / %33,7 ✓); ruhu alan %66,4 → %70,7 ✓; **Split planı %55,1 → %52,2** (bandın içinde: Split'in ejder kararı takas, ejder değerlenince takas pahalılaştı). 15. dk 5.000+ önde %80,3 → %82,6 (hedef %70-80, hafif üstünde).

### 8.83 Uygulama: Locke, Zaahen, Yunara (170 → 173)

Yol §8.22'yle aynı (taslak geçici havuzda ölçülür, onaydan sonra yazılır). Farklar:

| Konu | Nerede | Karar ve neden |
|---|---|---|
| Kit bilgisi | internet (LoL Wiki, Mobalytics, U.GG, Dot Esports, Strafe vb.) | Kullanıcı: Claude araştırsın, taslak çıkarsın. Kitten etiketlere: Zaahen dirilme + can çalma (fl 2), çekme (pick 1), duvar aşan atılma (mob 2), split 2, alan ultisi (aoe 1); Locke çivi atışı (poke 1, pick 2), kill'de sıfırlanan blink (mob 3, dive 2), zincirleme infaz (aoe 1); Yunara kritik vuruşlu nişancı, ulti dışında atılma yok (mob 1), sıçrayan vuruş (aoe 1), lazer (poke 1). Locke'un temel saldırı menzili kaynaklarda net değil: melee yazıldı. |
| Taslak ölçümü | geçici havuz, 6 seed × 10.000 draft paralel | 60.000 draft'a denk, ~2,5 dk (tek koşu ~10 dk). Zaahen ilk taslakta (en 2, dive 2, l 7) %58,3 → en 1, dive 1 %54,1 → l 6 %52,4 (seçildi). Kullanıcı: Yunara geç 9 → 8 (hiper taşıyıcı tipinden çıkar: `l` ≥ 9 gerekir). |
| Havuza yazma | `data/champions.json` | Her kayıt kendi koridor grubunun sonuna (Zaahen top, Locke mid, Yunara adc), 3 satırlık kompakt biçim; not satırı "gerçek oyundakilerin hepsi". Yazılan 173 kayıt ölçülen taslakla birebir karşılaştırıldı. |
| Portreler | `npm run icons` | Data Dragon 16.24.1'e çıkmıştı: eski 170 portre bayt bayt aynı, 3 yeni portre + splash. Betiğin harita ikonlarına (kule, inhibitör, nexus) ve kaynak notlarına dokunduğu değişiklikler geri alındı (bu işle ilgisiz); `champions/SOURCE.txt`'e yeni üçün sürümü bir satır. |
| Counter | `data/matchups.json` | Üçünün verisi yok: K1'de nötr. Counter verisi yenilenince girer (CLAUDE.md çalışma notu). |
| K13 | `TeamRules.cs` | Yeni ikili yok. |
| Sayıya bağlı test ve yorumlar | `ChampionEndpointsTests` (ad da), `LobbyEndpointsTests`, `HomePage.tsx` | 170 → 173 (bo5 fearless: 40 kilit, 133 kalır). |

Doğrulama: .NET Domain 165, Engine 277, Api 114, Gateway 52; web lint + 70 test + build; `--check` 2 bilinçli uyarı (Kayle, Nilah).

**CI (aynı commit):** CI §8.45'ten beri kırmızıydı, hep aynı test: `BalancedPlanFingerprintTests`. Teşhis: maç metni Windows'ta ve Linux konteynerinde (`mcr.microsoft.com/dotnet/sdk:10.0`) döküldü; 400 maçın olayları birebir aynı, sadece 2 maçta karnedeki kazanma ihtimali 17. hanede farklı (`Math.Exp` platformun kütüphanesinden, son bit). Kültür değil (invariant kültürle de yerelde geçiyordu). Düzeltme sadece testte: ihtimal parmak izine `"F9"` ile; yeni hash iki platformda aynı. Motor değişmedi. Testin arkasında ikinci sorun çıktı: CI'ın docker işi (dotnet geçmeden koşmuyordu) API imajında düştü. `.dockerignore` `data/`'dan sadece `champions.json`'u geçiriyordu; §8.70'ten beri `map-graph.json` (API + gateway'deki web derlemesi), §8.77'den beri `matchups.json` (API) imaja girmiyordu, imaj derlenmiyordu. İkisi istisnaya eklendi; iki imaj yerelde derlendi.

**Denge** (DENGE.md "Locke, Zaahen, Yunara"): Zaahen %52,4, Locke %50,5, Yunara %46,0 (bandın alt sınırı).
