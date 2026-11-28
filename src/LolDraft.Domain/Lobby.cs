namespace LolDraft.Domain;

/// <summary>
/// Lobi (DESIGN.md §2, §8.4): iki takım koltuğu ve oynanacak seri.
/// Açan oyuncu A koltuğuna oturur, linkle gelen B'ye; boş koltuk bir kez alınır.
/// Koltuk renk değildir: renk her maç seriden gelir (<see cref="Series.SideOf"/>).
/// Oyuncunun hamleleri buradan geçer: yetki (lobide mi), koltuk → renk çevirisi ve tekrar koruması burada,
/// draft kuralları <see cref="DraftSession"/>'da. Zamana bağlı kararlar (zaman aşımı, hükmen galibiyet,
/// kapanış) <see cref="Advance"/>'ta.
/// </summary>
public sealed class Lobby
{
    /// <summary>Seri başladıktan sonra bu kadar kesintisiz bağlı olmayan oyuncu seriyi hükmen kaybeder (karar 2026-11-10).</summary>
    public static readonly TimeSpan ForfeitAfter = TimeSpan.FromMinutes(2);

    /// <summary>Kimse bağlı değilse lobi bu kadar sonra kapanır (karar 2026-11-11).</summary>
    public static readonly TimeSpan EmptyCloseAfter = TimeSpan.FromMinutes(5);

    /// <summary>Bu kadar hareketsiz kalan lobi kapanır, bağlı oyuncu olsa da (DESIGN.md §8.6).</summary>
    public static readonly TimeSpan IdleCloseAfter = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Lobinin en uzun ömrü: açılıştan bu kadar sonra kapanır, oyun sürse de (karar 2026-11-17; 2 saatte ~20 maç
    /// oynanır, bo5'e fazlasıyla yeter). Misafir JWT'si de 2 saat: lobi token'dan önce kapanır, token lobi içinde dolmaz.
    /// </summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(2);

    // Son 64 hamle kimliği hatırlanır: çift tıklama milisaniyeler içinde gelir, bir draft ~30 hamle.
    private const int RecentActionCapacity = 64;

    private readonly Dictionary<TeamSlot, PlayerId> _seats = [];
    private readonly HashSet<TeamSlot> _ready = [];
    private readonly Dictionary<(PlayerId, ActionId), Result> _recentActions = [];
    private readonly Queue<(PlayerId, ActionId)> _recentOrder = new();

    // Bağlantı takibi: koltuk başına açık bağlantı sayısı (aynı oyuncu iki sekme açabilir) ve
    // sayı sıfıra düştüğü an. Oturmuş ama bağlı olmayan koltuk "yok" sayılır.
    private readonly Dictionary<TeamSlot, int> _connections = [];
    private readonly Dictionary<TeamSlot, Instant> _absentSince = [];

    // Koltuk anahtarlarının özeti (rejoin): her koltukta en fazla bir geçerli anahtar, kullanılınca yenisiyle değişir.
    private readonly Dictionary<TeamSlot, RejoinKey> _rejoinKeys = [];

    // Oyuncunun girerken verdiği takım adı; vermediyse koltuk adsız (arayüz "Sen" / "Rakip" yazar).
    private readonly Dictionary<TeamSlot, TeamName> _names = [];

    // Turnuva maçı (§8.69): iki oyuncu baştan oturur, hükmen sayacı seri başlamadan da işler (gelmeyen elenir).
    private bool _forfeitBeforeStart;

    private Lobby(LobbyCode code, Series series, PlayerId host, TeamName? hostName, Instant now)
    {
        Code = code;
        Series = series;
        Seat(TeamSlot.A, host, hostName, now);
        LastActivity = now;
        CreatedAt = now;
    }

    /// <summary>
    /// Seri ayarları lobi açılırken doğrulanır: havuza sığmayan kombinasyon (ör. 40'lık havuzda
    /// fearless bo5) daha lobi oluşmadan reddedilir, rakip davet edildikten sonra değil.
    /// </summary>
    public static Result<Lobby> Create(
        LobbyCode code, PlayerId host, SeriesFormat format, bool fearless, IEnumerable<ChampionId> pool,
        TeamSlot firstBlue, Instant now, TeamName? hostName = null)
    {
        var series = Series.Start(format, fearless, pool, firstBlue);
        return series.IsSuccess
            ? Result<Lobby>.Ok(new Lobby(code, series.Value, host, hostName, now))
            : Result<Lobby>.Fail(series.Error!);
    }

    /// <summary>
    /// Turnuvanın eşleşme lobisi (§8.69): iki oyuncu sunucu tarafından baştan oturtulur (davet yok). Biri 2 dk
    /// bağlanmazsa ve rakibi bağlıysa seri başlamadan da hükmen kaybeder: turnuva gelmeyen için takılmaz.
    /// </summary>
    public static Result<Lobby> CreateForTournament(
        LobbyCode code, (PlayerId Player, TeamName? Name) a, (PlayerId Player, TeamName? Name) b, SeriesFormat format,
        bool fearless, IEnumerable<ChampionId> pool, TeamSlot firstBlue, Instant now)
    {
        var lobby = Create(code, a.Player, format, fearless, pool, firstBlue, now, a.Name);
        if (lobby.IsFailure)
            return lobby;

        lobby.Value.Seat(TeamSlot.B, b.Player, b.Name, now);
        lobby.Value._forfeitBeforeStart = true;
        return lobby;
    }

    public LobbyCode Code { get; }

    public Series Series { get; }

    public bool IsFull => _seats.Count == Enum.GetValues<TeamSlot>().Length;

    /// <summary>Lobinin açıldığı an (<see cref="MaxLifetime"/> buna bakar; hamleler bunu değiştirmez).</summary>
    public Instant CreatedAt { get; }

    /// <summary>Son hamle, katılma, bağlanma ya da kopma anı (hareketsizlik kapanışı buna bakar).</summary>
    public Instant LastActivity { get; private set; }

    /// <summary>
    /// Görünür durumun sürümü: her değişimde (oturma, bağlanma, kopma, başarılı yeni hamle, saatin değiştirdiği tik)
    /// bir artar. Görüntü kilit altında bu sayıyla üretilir ama yayın kilidin dışında gider; iki yayın ağda yer
    /// değiştirirse istemci elindekinden küçük ya da eşit sürümü atar (DESIGN.md §8.12).
    /// Örnek: "A hazır" (7) ve "draft başladı" (8) ters gelirse istemci 8'i gösterir, 7'yi atar.
    /// </summary>
    public long Revision { get; private set; }

    public PlayerId? PlayerAt(TeamSlot seat) => _seats.TryGetValue(seat, out var player) ? player : null;

    /// <summary>Koltuktaki takımın adı; oyuncu ad vermediyse ya da koltuk boşsa null.</summary>
    public TeamName? NameOf(TeamSlot seat) => _names.TryGetValue(seat, out var name) ? name : null;

    /// <summary>Sıradaki draft için hazır olan koltuklar.</summary>
    public IReadOnlySet<TeamSlot> ReadySeats => _ready;

    public bool IsConnected(TeamSlot seat) => _connections.GetValueOrDefault(seat) > 0;

    /// <summary>Oturmuş ama bağlı olmayan koltuğun ne zamandan beri yok olduğu; bağlıysa ya da boşsa null.</summary>
    public Instant? AbsentSince(TeamSlot seat) => _absentSince.TryGetValue(seat, out var since) ? since : null;

    /// <summary>Oyuncunun koltuğu; lobide değilse null. Yetki kontrolünün dayanağı.</summary>
    public TeamSlot? SeatOf(PlayerId player)
    {
        foreach (var (seat, seated) in _seats)
        {
            if (seated == player)
                return seat;
        }

        return null;
    }

    /// <summary>Oyuncuyu ilk boş koltuğa oturtur. Bağlanana kadar "yok" sayılır.</summary>
    public Result<TeamSlot> Join(PlayerId player, Instant now, TeamName? name = null)
    {
        if (SeatOf(player) is not null)
            return Result<TeamSlot>.Fail(LobbyErrors.AlreadyInLobby);

        foreach (var seat in Enum.GetValues<TeamSlot>())
        {
            if (!_seats.ContainsKey(seat))
            {
                Seat(seat, player, name, now);
                LastActivity = now;
                return Result<TeamSlot>.Ok(seat);
            }
        }

        return Result<TeamSlot>.Fail(LobbyErrors.Full);
    }

    /// <summary>
    /// Oturan oyuncunun koltuk anahtarını (özetini) kaydeder. Application oturtmayla aynı kilit içinde, hemen ardından
    /// çağırır: dışarıdan bakan anahtarsız koltuk görmez. Önceki anahtar varsa geçersiz olur.
    /// </summary>
    public Result AssignRejoinKey(PlayerId player, RejoinKey key)
    {
        if (SeatOf(player) is not { } seat)
            return Result.Fail(LobbyErrors.NotInLobby);

        _rejoinKeys[seat] = key;
        return Result.Ok();
    }

    /// <summary>
    /// Koltuk anahtarıyla koltuğu geri verir: eşleşen koltuğun oyuncusu döner (yeni token aynı oyuncuya verilir).
    /// Anahtar tek kullanımlıktır: <paramref name="next"/> eskisinin yerine geçer, aynı anahtar ikinci kez çalışmaz.
    /// Görünür durum değişmez (bağlanınca değişir); bu yüzden sürüm artmaz.
    /// </summary>
    public Result<(PlayerId Player, TeamSlot Seat)> Rejoin(RejoinKey presented, RejoinKey next, Instant now)
    {
        foreach (var (seat, key) in _rejoinKeys)
        {
            if (key != presented)
                continue;

            _rejoinKeys[seat] = next;
            LastActivity = now;
            return Result<(PlayerId, TeamSlot)>.Ok((_seats[seat], seat));
        }

        return Result<(PlayerId, TeamSlot)>.Fail(LobbyErrors.RejoinRejected);
    }

    /// <summary>Oyuncunun bir bağlantısı açıldı (hub). Birden fazla sekme ayrı ayrı sayılır.</summary>
    public Result Connect(PlayerId player, Instant now)
    {
        if (SeatOf(player) is not { } seat)
            return Result.Fail(LobbyErrors.NotInLobby);

        _connections[seat] = _connections.GetValueOrDefault(seat) + 1;
        _absentSince.Remove(seat);
        LastActivity = now;
        Revision++;
        return Result.Ok();
    }

    /// <summary>Oyuncunun bir bağlantısı kapandı. Son bağlantısıysa "yok" sayacı o an başlar.</summary>
    public Result Disconnect(PlayerId player, Instant now)
    {
        if (SeatOf(player) is not { } seat)
            return Result.Fail(LobbyErrors.NotInLobby);

        var remaining = Math.Max(0, _connections.GetValueOrDefault(seat) - 1);
        _connections[seat] = remaining;
        if (remaining == 0)
            _absentSince[seat] = now;
        LastActivity = now;
        Revision++;
        return Result.Ok();
    }

    /// <summary>
    /// Oyuncu sıradaki maç için hazır. İki koltuk da hazır olunca draft başlar ve hazırlar sıfırlanır
    /// (serinin sonraki maçında yeniden "hazır" denir).
    /// </summary>
    public Result Ready(PlayerId player, ActionId action, DraftTimings timings, Instant now) =>
        Once(player, action, now, seat =>
        {
            if (!IsFull)
                return Result.Fail(LobbyErrors.NotFull);
            if (Series.IsFinished)
                return Result.Fail(SeriesErrors.SeriesFinished);
            if (Series.CurrentDraft is not null)
                return Result.Fail(SeriesErrors.GameInProgress);

            _ready.Add(seat);
            if (_ready.Count < _seats.Count)
                return Result.Ok();

            var draft = Series.StartDraft(timings, now);
            if (draft.IsFailure)
                return Result.Fail(draft.Error!);

            _ready.Clear();
            return Result.Ok();
        });

    public Result Ban(PlayerId player, ActionId action, ChampionId champion, Instant now) =>
        OnDraft(player, action, now, (draft, side) => draft.Ban(side, champion, now));

    public Result Pick(PlayerId player, ActionId action, ChampionId champion, Instant now) =>
        OnDraft(player, action, now, (draft, side) => draft.Pick(side, champion, now));

    /// <summary>Ban adımını bilerek boş geçer ("Ban yok", §8.33).</summary>
    public Result SkipBan(PlayerId player, ActionId action, Instant now) =>
        OnDraft(player, action, now, (draft, side) => draft.SkipBan(side, now));

    /// <summary>
    /// Oyuncunun ön izlemesi (rakibe gider, §8.32). Hamle değil: durum, revizyon ve son hareket zamanı değişmez,
    /// tekrar koruması da yok (kaybolan ön izleme yeniden denenmez). Renk koltuktan gelir, istemciden değil.
    /// </summary>
    public Result<DraftPreview> Preview(PlayerId player, ChampionId? champion, Instant now)
    {
        if (SeatOf(player) is not { } seat)
            return Result<DraftPreview>.Fail(LobbyErrors.NotInLobby);
        if (Series.CurrentDraft is not { } draft)
            return Result<DraftPreview>.Fail(DraftErrors.PhaseClosed);

        var side = Series.SideOf(seat);
        var step = draft.Preview(side, champion, now);
        return step.IsFailure
            ? Result<DraftPreview>.Fail(step.Error!)
            : Result<DraftPreview>.Ok(new DraftPreview(side, step.Value, champion));
    }

    public Result SwapRoles(PlayerId player, ActionId action, Role a, Role b, Instant now) =>
        OnDraft(player, action, now, (draft, side) => draft.SwapRoles(side, a, b, now));

    public Result LockLineup(PlayerId player, ActionId action, Instant now) =>
        OnDraft(player, action, now, (draft, side) => draft.LockLineup(side, now));

    /// <summary>Oyun planını seçer (DESIGN.md §4.10). Renk koltuktan; iki takım da seçince draft biter, maç oynanır.</summary>
    public Result ChoosePlan(PlayerId player, ActionId action, MatchPlan plan, Instant now) =>
        OnDraft(player, action, now, (draft, side) => draft.ChoosePlan(side, plan, now));

    /// <summary>Plan kilidini açar (§8.58): rakip seçmeden önce, süre içinde başka plan seçilebilsin.</summary>
    public Result UnlockPlan(PlayerId player, ActionId action, Instant now) =>
        OnDraft(player, action, now, (draft, side) => draft.UnlockPlan(side, now));

    /// <summary>
    /// Draft'ı biten maç karar anlarıyla oynanmaya başlar (DESIGN.md §4.10 ②). Simülasyonu dışarısı yapar; Domain sadece
    /// seed'i, cevaplanmış kararları ve bekleyen kararı tutar.
    /// </summary>
    public Result StartMatch(uint seed, Instant now)
    {
        var started = Series.StartLive(seed);
        return Changed(started.IsSuccess ? Result.Ok() : Result.Fail(started.Error!), now);
    }

    /// <summary>Oynanan maç bir karar anına geldi: iki takım seçene (ya da süre dolana) kadar bekler.</summary>
    public Result AskDecision(PendingDecision decision, Instant now)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return Changed(Series.Live is { } live ? live.Ask(decision) : Result.Fail(DecisionErrors.NoDecision), now);
    }

    /// <summary>Oyuncunun karar anındaki seçimi (gizli; rakip sadece "seçti"yi görür). Renk koltuktan.</summary>
    public Result Decide(PlayerId player, ActionId action, MatchDecisionOption option, Instant now) =>
        Once(player, action, now, seat => Series.Live?.Pending is { } pending
            ? pending.Choose(Series.SideOf(seat), option, now)
            : Result.Fail(DecisionErrors.NoDecision));

    /// <summary>İki takım da seçti (ya da süre doldu): cevap kesinleşir, maç kaldığı yerden yeniden simüle edilir.</summary>
    public Result CommitDecision(Instant now) =>
        Changed(Series.Live is { } live ? live.Commit() : Result.Fail(DecisionErrors.NoDecision), now);

    /// <summary>
    /// Draft'ı biten maçın sonucunu seriye yazar (DESIGN.md §8.3: dışarıdan tek kapı). Simülasyonu dışarısı yapar
    /// (Domain motoru bilmez): draft bitince Application maçı oynatır, kazanan rengi ve maçın kimliğini buraya verir.
    /// Seri skoru takıma çevirir, renkleri değiştirir, fearless kilitlerini günceller; sonraki maç için yeniden "hazır" denir.
    /// </summary>
    public Result RecordGame(Side winner, MatchId match, Instant now)
    {
        var result = Series.RecordGame(winner, match);
        if (result.IsFailure)
            return result;

        LastActivity = now;
        Revision++;
        return result;
    }

    /// <summary>
    /// Lobi saatinin tiki (sunucunun arka plan döngüsü çağırır): zamana bağlı ne varsa yürütür, sırayla:
    /// <list type="number">
    /// <item>Kapanış: kimse bağlı değilse son çıkıştan 5 dk sonra; ya da 30 dk hiç hareket yoksa.</item>
    /// <item>Hükmen galibiyet: seri başladıktan sonra bir oyuncu 2 dk kesintisiz yoksa ve rakibi bağlıysa.
    /// İkisi birden yoksa kimse kazanmaz; lobi 1. maddeyle kapanır.</item>
    /// <item>Zaman aşımı: draft adımının süresi dolduysa boş ban / rastgele pick / swap biter / plan fazı biter; karar
    /// anının süresi dolduysa seçmeyen planının varsayılanını oynar (maçı Application yeniden simüle eder).</item>
    /// </list>
    /// Hamleyle yarışmaz: ikisi de lobinin kilidinden geçer; süre dolduktan sonra gelen hamleyi
    /// <see cref="DraftSession"/> zaten reddeder (turn_expired), süre dolmadan zaman aşımı olmaz.
    /// </summary>
    public LobbyTick Advance(Instant now, IDraftRandom random)
    {
        ArgumentNullException.ThrowIfNull(random);

        if (ShouldClose(now))
            return LobbyTick.Closed;

        var changed = TryForfeit(now)
                      || (Series.CurrentDraft is { Deadline: { } deadline } draft && now >= deadline
                          && draft.Timeout(now, random).IsSuccess)
                      || Series.Live?.Pending?.Timeout(now) == true;
        if (!changed)
            return LobbyTick.Unchanged;

        Revision++;
        return LobbyTick.Changed;
    }

    private bool ShouldClose(Instant now)
    {
        if (now >= CreatedAt + MaxLifetime || now >= LastActivity + IdleCloseAfter)
            return true;

        // Kimse bağlı değil: en son çıkan da 5 dk'dır yok.
        var everyoneAway = _seats.Keys.All(seat => _absentSince.ContainsKey(seat));
        return everyoneAway && now >= _absentSince.Values.Max() + EmptyCloseAfter;
    }

    private bool TryForfeit(Instant now)
    {
        if ((!Series.HasStarted && !_forfeitBeforeStart) || Series.IsFinished)
            return false;

        foreach (var (seat, since) in _absentSince)
        {
            // Rakip de yoksa hükmen yok: iki taraf da kaçtıysa kazanan olmaz, lobi kapanır.
            if (now >= since + ForfeitAfter && IsConnected(seat.Opponent()))
                return Series.Forfeit(seat).IsSuccess;
        }

        return false;
    }

    private void Seat(TeamSlot seat, PlayerId player, TeamName? name, Instant now)
    {
        _seats[seat] = player;
        if (name is { } given)
            _names[seat] = given;
        _connections[seat] = 0;
        // Oturan oyuncu henüz bağlanmadı: bağlanana kadar "yok" (lobiyi açıp hiç gelmeyen için kapanış sayacı).
        _absentSince[seat] = now;
        Revision++;
    }

    // Sunucunun kendi adımı (oyuncu hamlesi değil): başarılıysa görünür durum değişti.
    private Result Changed(Result result, Instant now)
    {
        if (result.IsFailure)
            return result;

        LastActivity = now;
        Revision++;
        return result;
    }

    // Koltuk → bu maçtaki renk. Token renk taşımaz; renk her maç seriden okunur.
    private Result OnDraft(PlayerId player, ActionId action, Instant now, Func<DraftSession, Side, Result> act) =>
        Once(player, action, now, seat => Series.CurrentDraft is { } draft
            ? act(draft, Series.SideOf(seat))
            : Result.Fail(DraftErrors.PhaseClosed));

    /// <summary>
    /// Hamleyi bir kez uygular. Aynı oyuncudan aynı kimlikle ikinci istek gelirse hamle tekrarlanmaz,
    /// ilk sonuç (başarılı ya da hatalı) aynen döner.
    /// </summary>
    private Result Once(PlayerId player, ActionId action, Instant now, Func<TeamSlot, Result> act)
    {
        // Lobide olmayanın hamlesi hatırlanmaz: başkasının kimlik listesini dolduramasın.
        if (SeatOf(player) is not { } seat)
            return Result.Fail(LobbyErrors.NotInLobby);

        LastActivity = now;

        var key = (player, action);
        if (_recentActions.TryGetValue(key, out var previous))
            return previous;

        var result = act(seat);
        // Başarısız hamle durumu değiştirmez; tekrar gelen kimlik buraya hiç ulaşmaz (yukarıda döndü).
        if (result.IsSuccess)
            Revision++;

        _recentActions[key] = result;
        _recentOrder.Enqueue(key);
        if (_recentOrder.Count > RecentActionCapacity)
            _recentActions.Remove(_recentOrder.Dequeue());

        return result;
    }
}

/// <summary>Lobi saatinin bir tikinin sonucu.</summary>
public enum LobbyTick
{
    Unchanged,

    /// <summary>Durum değişti: yeni durum yayınlanır.</summary>
    Changed,

    /// <summary>Lobi kapanmalı: depodan silinir, bağlı olanlara haber verilir.</summary>
    Closed,
}
