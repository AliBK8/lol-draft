using LolDraft.Domain;
using static LolDraft.Domain.Tests.DraftTestKit;

namespace LolDraft.Domain.Tests;

/// <summary>Oynanan maç ve karar anları (DESIGN.md §4.10 ②): seçim gizli ve tek seferlik, süre dolunca planın varsayılanı.</summary>
public sealed class LobbyDecisionTests
{
    private static readonly LobbyCode Code = LobbyCode.FromBytes(new byte[16]);
    private static readonly MatchDecisionAnswer Defaults = new(MatchDecisionOption.Fight, MatchDecisionOption.Trade);

    private readonly PlayerId _host = PlayerId.FromBytes(Enumerable.Repeat((byte)1, 16).ToArray());
    private readonly PlayerId _guest = PlayerId.FromBytes(Enumerable.Repeat((byte)2, 16).ToArray());

    [Fact]
    public void Draft_bitmeden_mac_baslamaz_bitince_bir_kez_baslar()
    {
        var undrafted = DraftedLobby(complete: false);
        Assert.Equal(SeriesErrors.DraftNotCompleted, undrafted.StartMatch(7, T0).Error);

        var lobby = DraftedLobby();
        var before = lobby.Revision;
        Assert.True(lobby.StartMatch(7, T0).IsSuccess);
        Assert.Equal(7u, lobby.Series.Live!.Seed);
        Assert.Equal(before + 1, lobby.Revision);
        Assert.Equal(SeriesErrors.GameInProgress, lobby.StartMatch(8, T0).Error);
        // Maç sürerken sıradaki draft başlamaz.
        Assert.Equal(SeriesErrors.GameInProgress, lobby.Ready(_host, Action(), DraftTimings.Default, T0).Error);
    }

    [Fact]
    public void Iki_taraf_secince_cevap_hazir_secim_tek_seferlik()
    {
        var lobby = Asked(deadline: T0 + TimeSpan.FromSeconds(30));

        // İlk maçta A mavi: host Mavi, guest Kırmızı.
        Assert.True(lobby.Decide(_host, Action(), MatchDecisionOption.Trade, T0).IsSuccess);
        var pending = lobby.Series.Live!.Pending!;
        Assert.True(pending.HasChosen(Side.Blue));
        Assert.False(pending.HasChosen(Side.Red));
        Assert.Null(pending.Answer);
        Assert.Equal(DecisionErrors.DecisionChosen, lobby.Decide(_host, Action(), MatchDecisionOption.Fight, T0).Error);

        Assert.True(lobby.Decide(_guest, Action(), MatchDecisionOption.Trade, T0).IsSuccess);
        Assert.Equal(new MatchDecisionAnswer(MatchDecisionOption.Trade, MatchDecisionOption.Trade), pending.Answer);

        Assert.True(lobby.CommitDecision(T0).IsSuccess);
        var live = lobby.Series.Live!;
        Assert.Null(live.Pending);
        Assert.Equal([new MatchDecisionAnswer(MatchDecisionOption.Trade, MatchDecisionOption.Trade)], live.Answers);
        Assert.Equal(810, live.ResumeGameSecond);
        Assert.Equal(DecisionErrors.NoDecision, lobby.Decide(_host, Action(), MatchDecisionOption.Fight, T0).Error);
    }

    [Fact]
    public void Sure_dolunca_secmeyen_varsayilani_oynar_gec_secim_reddedilir()
    {
        var deadline = T0 + TimeSpan.FromSeconds(30);
        var lobby = Asked(deadline);
        Assert.True(lobby.Decide(_guest, Action(), MatchDecisionOption.Fight, T0).IsSuccess);

        // Süre dolmadan saat bir şey yapmaz.
        Assert.Equal(LobbyTick.Unchanged, lobby.Advance(T0 + TimeSpan.FromSeconds(29), new FixedRandom(0)));
        Assert.Equal(DraftErrors.TurnExpired, lobby.Decide(_host, Action(), MatchDecisionOption.Trade, deadline).Error);

        Assert.Equal(LobbyTick.Changed, lobby.Advance(deadline, new FixedRandom(0)));
        // Mavi seçmedi: varsayılanı (savaş); Kırmızı'nın seçimi kalır.
        Assert.Equal(new MatchDecisionAnswer(MatchDecisionOption.Fight, MatchDecisionOption.Fight), lobby.Series.Live!.Pending!.Answer);
        Assert.Equal(LobbyTick.Unchanged, lobby.Advance(deadline, new FixedRandom(0)));
    }

    [Fact]
    public void Karar_sirasi_ve_gecersiz_secenek()
    {
        var lobby = DraftedLobby();
        lobby.StartMatch(1, T0);
        // Cevap listesinin sırası dışındaki karar açılmaz.
        Assert.Equal(SeriesErrors.GameInProgress,
            lobby.AskDecision(new PendingDecision(1, MatchDecisionKind.Dragon, 810, Defaults, T0), T0).Error);
        Assert.True(lobby.AskDecision(new PendingDecision(0, MatchDecisionKind.Dragon, 810, Defaults, T0 + TimeSpan.FromSeconds(9)), T0).IsSuccess);
        Assert.Equal(DecisionErrors.InvalidDecision, lobby.Decide(_host, Action(), (MatchDecisionOption)99, T0).Error);
        // Lobide olmayanın seçimi yok.
        var stranger = PlayerId.FromBytes(Enumerable.Repeat((byte)9, 16).ToArray());
        Assert.Equal(LobbyErrors.NotInLobby, lobby.Decide(stranger, Action(), MatchDecisionOption.Fight, T0).Error);
    }

    // Her tür kendi seçeneklerini kabul eder: ejderde savaş / takas, geç oyunda split / grup.
    [Fact]
    public void Gec_oyun_karari_sadece_split_ya_da_grup_kabul_eder()
    {
        var lobby = DraftedLobby();
        lobby.StartMatch(1, T0);
        var defaults = new MatchDecisionAnswer(MatchDecisionOption.Split, MatchDecisionOption.Group);
        Assert.True(lobby.AskDecision(new PendingDecision(0, MatchDecisionKind.LateGame, 1470, defaults, T0 + TimeSpan.FromSeconds(9)), T0).IsSuccess);

        Assert.Equal(DecisionErrors.InvalidDecision, lobby.Decide(_host, Action(), MatchDecisionOption.Fight, T0).Error);
        Assert.True(lobby.Decide(_host, Action(), MatchDecisionOption.Group, T0).IsSuccess);
        Assert.Throws<ArgumentException>(() =>
            new PendingDecision(1, MatchDecisionKind.Dragon, 900, defaults, T0));
    }

    // Tek taraflı karar (§8.64, savaş sonrası / ace): sadece seçen takım seçer; diğerinin cevabı baştan varsayılanı ve
    // "seçti" görünür. Seçen seçince cevap hazır; süre dolarsa seçenin varsayılanı.
    [Fact]
    public void Tek_tarafli_kararda_sadece_secen_secer()
    {
        var lobby = DraftedLobby();
        lobby.StartMatch(1, T0);
        var defaults = new MatchDecisionAnswer(MatchDecisionOption.Reset, MatchDecisionOption.Reset);
        Assert.True(lobby.AskDecision(new PendingDecision(0, MatchDecisionKind.Ace, 1500, defaults, T0 + TimeSpan.FromSeconds(30),
            decider: Side.Red), T0).IsSuccess);
        var pending = lobby.Series.Live!.Pending!;
        Assert.Equal(Side.Red, pending.Decider);
        Assert.True(pending.HasChosen(Side.Blue));
        Assert.False(pending.HasChosen(Side.Red));

        // İlk maçta host Mavi: seçemez. Kırmızı (guest) ace seçeneği dışını seçemez.
        Assert.Equal(DecisionErrors.NotYourDecision, lobby.Decide(_host, Action(), MatchDecisionOption.Finish, T0).Error);
        Assert.Equal(DecisionErrors.InvalidDecision, lobby.Decide(_guest, Action(), MatchDecisionOption.Chase, T0).Error);
        Assert.True(lobby.Decide(_guest, Action(), MatchDecisionOption.Finish, T0).IsSuccess);
        Assert.Equal(new MatchDecisionAnswer(MatchDecisionOption.Reset, MatchDecisionOption.Finish), pending.Answer);

        // Süre dolarsa seçen varsayılanını oynar.
        var timed = DraftedLobby();
        timed.StartMatch(1, T0);
        var chase = new MatchDecisionAnswer(MatchDecisionOption.Push, MatchDecisionOption.Push);
        var deadline = T0 + TimeSpan.FromSeconds(30);
        timed.AskDecision(new PendingDecision(0, MatchDecisionKind.Chase, 1300, chase, deadline, decider: Side.Blue), T0);
        Assert.Null(timed.Series.Live!.Pending!.Answer);
        Assert.Equal(LobbyTick.Changed, timed.Advance(deadline, new FixedRandom(0)));
        Assert.Equal(chase, timed.Series.Live!.Pending!.Answer);
    }

    [Fact]
    public void Sonuc_yazilinca_oynanan_mac_kapanir()
    {
        var lobby = Asked(T0 + TimeSpan.FromSeconds(30));
        Assert.True(lobby.RecordGame(Side.Blue, NewMatch(), T0).IsSuccess);
        Assert.Null(lobby.Series.Live);
        Assert.Null(lobby.Series.CurrentDraft);
    }

    private Lobby Asked(Instant deadline)
    {
        var lobby = DraftedLobby();
        Assert.True(lobby.StartMatch(1, T0).IsSuccess);
        Assert.True(lobby.AskDecision(new PendingDecision(0, MatchDecisionKind.Dragon, 810, Defaults, deadline), T0).IsSuccess);
        return lobby;
    }

    // İki oyuncu hazır; 20 adım oynandı; complete ise dizilimler kilitli ve planlar seçili (draft bitti).
    private Lobby DraftedLobby(bool complete = true)
    {
        var lobby = Lobby.Create(Code, _host, SeriesFormat.Bo3, fearless: false, Pool, TeamSlot.A, T0).Value;
        lobby.Join(_guest, T0);
        lobby.Ready(_host, Action(), DraftTimings.Default, T0);
        lobby.Ready(_guest, Action(), DraftTimings.Default, T0);

        var draft = lobby.Series.CurrentDraft!;
        while (draft.CurrentStep is { } step)
        {
            var player = step.Side == Side.Blue ? _host : _guest;
            var champion = Pool.First(c => draft.Actions.All(a => a.Champion != c));
            var result = step.Kind == DraftActionKind.Ban
                ? lobby.Ban(player, Action(), champion, T0)
                : lobby.Pick(player, Action(), champion, T0);
            Assert.True(result.IsSuccess, result.Error?.Code);
        }

        if (complete)
        {
            lobby.LockLineup(_host, Action(), T0);
            lobby.LockLineup(_guest, Action(), T0);
            lobby.ChoosePlan(_host, Action(), MatchPlan.Balanced, T0);
            lobby.ChoosePlan(_guest, Action(), MatchPlan.Balanced, T0);
            Assert.NotNull(draft.Outcome);
        }

        return lobby;
    }

    private static ActionId Action() => ActionId.Create(Guid.NewGuid()).Value;
}
