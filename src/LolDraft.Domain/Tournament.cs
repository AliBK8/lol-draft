namespace LolDraft.Domain;

/// <summary>
/// 4 kişilik turnuva (§8.69, kullanıcı fikri 2026-11-29): 4 ayrı takım, 4. kişi girince kura (rastgele eşleşme), iki yarı
/// final aynı anda, kazananlar finalde. Her eşleşme sıradan bir 2 kişilik <see cref="Lobby"/>'de oynanır
/// (<see cref="Lobby.CreateForTournament"/>); turnuva sadece koltukları, kurayı, eşleşmeleri ve sonuçları tutar.
/// Lobileri Application açar ve durumlarını saat tikinde buraya bildirir (<see cref="Report"/>).
/// Örnek: Ali turnuvayı açar (koltuk 0), Ece, Can ve Su linkle gelir. Su girince kura: Can - Ali ve Su - Ece. Can ile
/// Su kazanır, final Can - Su açılır; Can kazanır, şampiyon koltuk 2.
/// Koltuk anahtarı (<see cref="RejoinKey"/>, özet) oyuncunun turnuvadaki kimliği: maçına girmek ve geri dönmek için.
/// </summary>
public sealed class Tournament
{
    public const int Size = 4;

    /// <summary>Turnuvanın en uzun ömrü (bo3 yarı final + bo5 final ~2 saat).</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(3);

    /// <summary>Bu kadar sürede dolmayan turnuva kapanır.</summary>
    public static readonly TimeSpan FillWithin = TimeSpan.FromMinutes(30);

    /// <summary>Bitmiş turnuva bu kadar daha açık kalır (ağaç ve maç linkleri görülsün).</summary>
    public static readonly TimeSpan KeepAfterFinish = TimeSpan.FromMinutes(30);

    private readonly List<TournamentSeat> _seats = [];
    private readonly List<TournamentPairing> _pairings = [];

    private Tournament(LobbyCode code, SeriesFormat semifinal, SeriesFormat final, bool fearless, Instant now)
    {
        Code = code;
        SemifinalFormat = semifinal;
        FinalFormat = final;
        Fearless = fearless;
        CreatedAt = now;
    }

    /// <summary>Açan koltuk 0'a oturur. Formatlar havuza sığmalı (fearless bo5 gibi; <see cref="Series"/> kuralı).</summary>
    public static Result<Tournament> Create(
        LobbyCode code, SeriesFormat semifinal, SeriesFormat final, bool fearless, IEnumerable<ChampionId> pool,
        PlayerId host, RejoinKey hostKey, Instant now, TeamName? hostName = null)
    {
        ArgumentNullException.ThrowIfNull(pool);
        var champions = pool.ToList();
        foreach (var format in new[] { semifinal, final })
        {
            var check = Series.Start(format, fearless, champions, TeamSlot.A);
            if (check.IsFailure)
                return Result<Tournament>.Fail(check.Error!);
        }

        var tournament = new Tournament(code, semifinal, final, fearless, now);
        tournament._seats.Add(new TournamentSeat(0, host, hostKey, hostName));
        return Result<Tournament>.Ok(tournament);
    }

    public LobbyCode Code { get; }

    public SeriesFormat SemifinalFormat { get; }

    public SeriesFormat FinalFormat { get; }

    public bool Fearless { get; }

    public Instant CreatedAt { get; }

    /// <summary>Turnuvanın bittiği an (final bitti ya da oynanamaz oldu); sürüyorsa null.</summary>
    public Instant? FinishedAt { get; private set; }

    public bool IsFinished => FinishedAt is not null;

    /// <summary>Şampiyon koltuk; turnuva sürüyorsa ya da kimse kazanamadıysa null.</summary>
    public int? Champion { get; private set; }

    public bool IsFull => _seats.Count == Size;

    public IReadOnlyList<TournamentSeat> Seats => _seats;

    /// <summary>Kurada yarı finaller (0, 1), sonra final (2).</summary>
    public IReadOnlyList<TournamentPairing> Pairings => _pairings;

    /// <summary>Koltuk anahtarı eşleşen koltuk; yoksa null.</summary>
    public int? SeatOf(RejoinKey key) => _seats.FirstOrDefault(s => s.Key == key)?.Index;

    /// <summary>
    /// Sıradaki boş koltuğa oturur. 4. kişi oturunca kura çekilir: koltuklar karıştırılır, ilk ikisi 1. yarı final,
    /// son ikisi 2. yarı final.
    /// </summary>
    public Result<int> Join(PlayerId player, RejoinKey key, IDraftRandom random, TeamName? name = null)
    {
        ArgumentNullException.ThrowIfNull(random);
        if (IsFull)
            return Result<int>.Fail(LobbyErrors.Full);
        if (_seats.Any(s => s.Player == player))
            return Result<int>.Fail(LobbyErrors.AlreadyInLobby);

        var seat = _seats.Count;
        _seats.Add(new TournamentSeat(seat, player, key, name));
        if (IsFull)
            Draw(random);
        return Result<int>.Ok(seat);
    }

    /// <summary>Eşleşmenin lobisi açıldı (Application açar; eşleşmenin ilk koltuğu lobide A, ikincisi B).</summary>
    public Result AttachLobby(int pairing, LobbyCode lobby)
    {
        if (pairing < 0 || pairing >= _pairings.Count)
            throw new ArgumentOutOfRangeException(nameof(pairing), pairing, "Böyle bir eşleşme yok.");
        if (_pairings[pairing].Lobby is not null)
            return Result.Fail(SeriesErrors.GameInProgress);

        _pairings[pairing].Lobby = lobby;
        return Result.Ok();
    }

    /// <summary>
    /// Eşleşmenin lobisinden gelen durum (saat tiki). Seri bittiyse kazanan yazılır; iki yarı final de belli olunca final
    /// açılır, final bitince turnuva biter.
    /// </summary>
    public void Report(int pairing, PairingProgress progress, Instant now)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var p = _pairings[pairing];
        if (p.IsDecided)
            return;

        p.Progress = progress;
        if (progress.Winner is not null)
            Settle(now);
    }

    /// <summary>
    /// Eşleşmenin lobisi kazanansız kapandı (ikisi de gitti, süre doldu): kimse tur atlamaz. Yarı final böyle biterse
    /// diğer yarı finalin kazananı rakipsiz şampiyon olur; ikisi de böyleyse şampiyon yok.
    /// </summary>
    public void Void(int pairing, Instant now)
    {
        var p = _pairings[pairing];
        if (p.IsDecided)
            return;

        p.IsVoid = true;
        Settle(now);
    }

    /// <summary>Koltuğun şu anki (en son açılan) eşleşmesinin sırası; maçı yoksa null.</summary>
    public int? CurrentPairingOf(int seat)
    {
        for (var i = _pairings.Count - 1; i >= 0; i--)
        {
            if (_pairings[i].Has(seat) && _pairings[i].Lobby is not null)
                return i;
        }

        return null;
    }

    /// <summary>Kapanmalı mı: 3 saat doldu, 30 dk'da dolmadı ya da bitişinden 30 dk geçti.</summary>
    public bool ShouldClose(Instant now) =>
        now >= CreatedAt + MaxLifetime
        || (!IsFull && now >= CreatedAt + FillWithin)
        || (FinishedAt is { } finished && now >= finished + KeepAfterFinish);

    // Kura: Fisher-Yates ile karıştır, sırayla ikişer eşle.
    private void Draw(IDraftRandom random)
    {
        var order = Enumerable.Range(0, Size).ToArray();
        for (var i = order.Length - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        _pairings.Add(new TournamentPairing(TournamentRound.Semifinal, order[0], order[1], SemifinalFormat));
        _pairings.Add(new TournamentPairing(TournamentRound.Semifinal, order[2], order[3], SemifinalFormat));
    }

    // Yarı finaller belli olunca final (ya da rakipsiz şampiyon); final belli olunca bitiş.
    private void Settle(Instant now)
    {
        if (IsFinished)
            return;

        if (_pairings.FirstOrDefault(p => p.Round == TournamentRound.Final) is { } final)
        {
            if (final.IsDecided)
                Finish(final.Winner, now);
            return;
        }

        var semis = _pairings.Where(p => p.Round == TournamentRound.Semifinal).ToList();
        if (!semis.All(p => p.IsDecided))
            return;

        var winners = semis.Where(p => p.Winner is not null).Select(p => p.Winner!.Value).ToList();
        if (winners.Count == 2)
            _pairings.Add(new TournamentPairing(TournamentRound.Final, winners[0], winners[1], FinalFormat));
        else
            Finish(winners.Count == 1 ? winners[0] : null, now);
    }

    private void Finish(int? champion, Instant now)
    {
        Champion = champion;
        FinishedAt = now;
    }
}

/// <summary>Turnuvadaki koltuk: sıra (0-3), oyuncu, koltuk anahtarının özeti, takım adı (verilmediyse null).</summary>
public sealed record TournamentSeat(int Index, PlayerId Player, RejoinKey Key, TeamName? Name);

public enum TournamentRound
{
    Semifinal,
    Final,
}

/// <summary>Eşleşmenin lobideki aşaması (ağaçta gösterilir).</summary>
public enum PairingPhase
{
    /// <summary>Oyuncular bekleniyor ya da "hazır" denmedi (maç arası dahil).</summary>
    Waiting,
    Draft,
    Match,
    Finished,
}

/// <summary>
/// Eşleşmenin lobisinden alınan durum: aşama, lobideki koltuklara göre galibiyetler (A = eşleşmenin ilk koltuğu),
/// kazanan (lobideki koltuk) ve oynanan maçların kimlikleri (tekrar izleme).
/// </summary>
public sealed record PairingProgress(PairingPhase Phase, int WinsA, int WinsB, TeamSlot? Winner, IReadOnlyList<MatchId> Games);

/// <summary>Bir eşleşme: tur, iki turnuva koltuğu (lobide A ve B), seri formatı, lobisi ve son durumu.</summary>
public sealed class TournamentPairing
{
    internal TournamentPairing(TournamentRound round, int seatA, int seatB, SeriesFormat format)
    {
        Round = round;
        SeatA = seatA;
        SeatB = seatB;
        Format = format;
    }

    public TournamentRound Round { get; }

    /// <summary>Lobide A koltuğundaki turnuva koltuğu.</summary>
    public int SeatA { get; }

    /// <summary>Lobide B koltuğundaki turnuva koltuğu.</summary>
    public int SeatB { get; }

    public SeriesFormat Format { get; }

    /// <summary>Eşleşmenin lobisi; henüz açılmadıysa null.</summary>
    public LobbyCode? Lobby { get; internal set; }

    /// <summary>Lobiden son bildirilen durum; henüz yoksa null.</summary>
    public PairingProgress? Progress { get; internal set; }

    /// <summary>Lobisi kazanansız kapandı: kimse tur atlamadı.</summary>
    public bool IsVoid { get; internal set; }

    /// <summary>Kazanan turnuva koltuğu; sürüyorsa ya da geçersizse null.</summary>
    public int? Winner => Progress?.Winner switch
    {
        TeamSlot.A => SeatA,
        TeamSlot.B => SeatB,
        _ => null,
    };

    public bool IsDecided => Winner is not null || IsVoid;

    public bool Has(int seat) => SeatA == seat || SeatB == seat;

    /// <summary>Turnuva koltuğunun bu eşleşmenin lobisindeki koltuğu.</summary>
    public TeamSlot SlotOf(int seat) => seat == SeatA ? TeamSlot.A
        : seat == SeatB ? TeamSlot.B
        : throw new ArgumentOutOfRangeException(nameof(seat), seat, "Koltuk bu eşleşmede değil.");
}
