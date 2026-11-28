using LolDraft.Domain;
using static LolDraft.Domain.Tests.DraftTestKit;

namespace LolDraft.Domain.Tests;

/// <summary>4 kişilik turnuva (§8.69): kura, yarı finaller, final, gelmeyen ve kapanış.</summary>
public sealed class TournamentTests
{
    private static readonly LobbyCode Code = LobbyCode.FromBytes(new byte[16]);

    // Sabit zar (hep 0): Fisher-Yates [0,1,2,3] → [1,2,3,0]; yarı finaller 1 - 2 ve 3 - 0.
    private static readonly IDraftRandom Zero = new FixedRandom(0);

    [Fact]
    public void Havuza_sigmayan_format_reddedilir()
    {
        // 40'lık havuzda fearless bo5 sığmaz (Series kuralı): final formatı da denetlenir.
        var result = Tournament.Create(Code, SeriesFormat.Bo1, SeriesFormat.Bo5, fearless: true, Pool, Player(1), Key(1), T0);
        Assert.Equal(DraftErrors.PoolTooSmall, result.Error);
    }

    [Fact]
    public void Dorduncu_kisi_girince_kura_cekilir()
    {
        var tournament = New();
        Assert.Equal(1, tournament.Join(Player(2), Key(2), Zero).Value);
        Assert.Equal(2, tournament.Join(Player(3), Key(3), Zero).Value);
        Assert.Empty(tournament.Pairings);
        Assert.Equal(LobbyErrors.AlreadyInLobby, tournament.Join(Player(2), Key(9), Zero).Error);

        Assert.Equal(3, tournament.Join(Player(4), Key(4), Zero, TeamName.Create("Su").Value).Value);
        Assert.True(tournament.IsFull);
        Assert.Equal([(1, 2), (3, 0)], tournament.Pairings.Select(p => (p.SeatA, p.SeatB)));
        Assert.All(tournament.Pairings, p => Assert.Equal(SeriesFormat.Bo1, p.Format));
        Assert.Equal(LobbyErrors.Full, tournament.Join(Player(5), Key(5), Zero).Error);

        Assert.Equal(3, tournament.SeatOf(Key(4)));
        Assert.Null(tournament.SeatOf(Key(9)));
        Assert.Equal("Su", tournament.Seats[3].Name?.Value);
    }

    [Fact]
    public void Yari_finaller_bitince_final_final_bitince_sampiyon()
    {
        var tournament = Drawn();
        Assert.Null(tournament.CurrentPairingOf(1));
        tournament.AttachLobby(0, Lobby(10));
        tournament.AttachLobby(1, Lobby(11));
        Assert.Equal(0, tournament.CurrentPairingOf(1));
        Assert.Equal(SeriesErrors.GameInProgress, tournament.AttachLobby(0, Lobby(12)).Error);

        // 1. yarı finali lobideki B (koltuk 2) alır; 2. sürüyor: final yok.
        tournament.Report(0, Done(TeamSlot.B), T0);
        Assert.Equal(2, tournament.Pairings[0].Winner);
        Assert.Equal(2, tournament.Pairings.Count);

        // 2. yarı finali A (koltuk 3) alır: final 2 - 3, final formatıyla.
        tournament.Report(1, Done(TeamSlot.A), T0);
        var final = tournament.Pairings[2];
        Assert.Equal((TournamentRound.Final, 2, 3, SeriesFormat.Bo3), (final.Round, final.SeatA, final.SeatB, final.Format));
        Assert.Null(final.Lobby);
        // Finalin lobisi açılana kadar finalistin güncel eşleşmesi yarı finali.
        Assert.Equal(1, tournament.CurrentPairingOf(3));

        tournament.AttachLobby(2, Lobby(12));
        Assert.Equal(2, tournament.CurrentPairingOf(3));
        tournament.Report(2, new PairingProgress(PairingPhase.Match, 1, 0, null, []), T0);
        Assert.False(tournament.IsFinished);

        var end = T0 + TimeSpan.FromMinutes(50);
        tournament.Report(2, Done(TeamSlot.B), end);
        Assert.True(tournament.IsFinished);
        Assert.Equal(3, tournament.Champion);
        // Biten turnuva 30 dk daha açık.
        Assert.False(tournament.ShouldClose(end + TimeSpan.FromMinutes(29)));
        Assert.True(tournament.ShouldClose(end + Tournament.KeepAfterFinish));
    }

    [Fact]
    public void Kazanansiz_kapanan_yari_final_digerinin_kazananini_sampiyon_yapar()
    {
        var tournament = Drawn();
        tournament.Void(0, T0);
        Assert.False(tournament.IsFinished);
        tournament.Report(1, Done(TeamSlot.B), T0);

        Assert.True(tournament.IsFinished);
        Assert.Equal(0, tournament.Champion);
        Assert.DoesNotContain(tournament.Pairings, p => p.Round == TournamentRound.Final);

        // İkisi de kazanansız: şampiyon yok.
        var empty = Drawn();
        empty.Void(0, T0);
        empty.Void(1, T0);
        Assert.True(empty.IsFinished);
        Assert.Null(empty.Champion);
    }

    [Fact]
    public void Dolmayan_turnuva_30_dk_sonra_her_turnuva_3_saatte_kapanir()
    {
        var open = New();
        Assert.False(open.ShouldClose(T0 + TimeSpan.FromMinutes(29)));
        Assert.True(open.ShouldClose(T0 + Tournament.FillWithin));

        var full = Drawn();
        Assert.False(full.ShouldClose(T0 + TimeSpan.FromHours(2)));
        Assert.True(full.ShouldClose(T0 + Tournament.MaxLifetime));
    }

    // Turnuva maçının lobisi: ikisi baştan oturur; biri 2 dk bağlanmazsa seri başlamadan hükmen kaybeder.
    [Fact]
    public void Turnuva_lobisinde_gelmeyen_seri_baslamadan_hukmen_kaybeder()
    {
        var lobby = Domain.Lobby.CreateForTournament(Lobby(20), (Player(1), null), (Player(2), TeamName.Create("Ece").Value),
            SeriesFormat.Bo3, fearless: false, Pool, TeamSlot.A, T0).Value;
        Assert.True(lobby.IsFull);
        Assert.Equal(TeamSlot.B, lobby.SeatOf(Player(2)));
        Assert.Equal("Ece", lobby.NameOf(TeamSlot.B)?.Value);

        lobby.Connect(Player(1), T0 + TimeSpan.FromSeconds(3));
        Assert.Equal(LobbyTick.Unchanged, lobby.Advance(T0 + TimeSpan.FromSeconds(119), Zero));
        Assert.Equal(LobbyTick.Changed, lobby.Advance(T0 + Domain.Lobby.ForfeitAfter, Zero));
        Assert.Equal(TeamSlot.A, lobby.Series.Winner);
        Assert.Equal(SeriesEndReason.Forfeit, lobby.Series.EndReason);
    }

    private static Tournament New() =>
        Tournament.Create(Code, SeriesFormat.Bo1, SeriesFormat.Bo3, fearless: false, Pool, Player(1), Key(1), T0).Value;

    private static Tournament Drawn()
    {
        var tournament = New();
        for (byte n = 2; n <= 4; n++)
            tournament.Join(Player(n), Key(n), Zero);
        return tournament;
    }

    private static PairingProgress Done(TeamSlot winner) =>
        new(PairingPhase.Finished, winner == TeamSlot.A ? 1 : 0, winner == TeamSlot.B ? 1 : 0, winner, [NewMatch()]);

    private static PlayerId Player(byte n) => PlayerId.FromBytes(Enumerable.Repeat(n, 16).ToArray());

    private static RejoinKey Key(byte n) => RejoinKey.FromBytes(Enumerable.Repeat(n, 32).ToArray());

    private static LobbyCode Lobby(byte n) => LobbyCode.FromBytes(Enumerable.Repeat(n, 16).ToArray());
}
