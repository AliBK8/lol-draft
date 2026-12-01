using System.Text.Json;
using LolDraft.Domain;
using LolDraft.Engine;
using LolDraft.Engine.Events;

namespace LolDraft.Application.Matches;

// Maçın JSON sözleşmesi (MatchReady olayı ve GET /api/matches/{id} aynı belge, DESIGN.md §8.16). Motor tipleri doğrudan
// serileştirilmez (Engine JSON bilmez, DESIGN.md §8.3); çeviri burada, elle. Olay tipleri DESIGN.md §4.9 tablosundaki adlarla.
// Dışarı çıkmayanlar: seed (DESIGN.md §8.6) ve puan dökümü (ScoreSheet, v2'den beri karara girmiyor).
// Belge maç oynandığı anda bir kez üretilir ve dondurulur: yayın da, diskteki kayıt da, tekrar izleme de aynı baytlar.

/// <summary>
/// Dondurulmuş maç belgesi: sözleşme sürümü + UTF-8 JSON. Motor ya da çeviri sonradan değişse de eski maç aynı kalır;
/// sözleşme kırılırsa <see cref="CurrentVersion"/> artar ve istemci eski sürümü ayrıca tanır.
/// </summary>
public sealed class Replay
{
    /// <summary>
    /// 2: iz eklendi (DESIGN.md §17, konumlu simülasyon). İstemci 1'i oynatmaz, sadece karnesini gösterir (§17.11 S2).
    /// </summary>
    public const int CurrentVersion = 2;

    public Replay(int version, ReadOnlyMemory<byte> json)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        Version = version;
        Json = json;
    }

    public int Version { get; }

    /// <summary>UTF-8 JSON (camelCase, ASP.NET'in web varsayılanları).</summary>
    public ReadOnlyMemory<byte> Json { get; }
}

/// <summary>Maç sonucu → dondurulmuş belge.</summary>
internal static class MatchReplay
{
    // ASP.NET'in Results.Ok ve SignalR'ın kullandığı biçimle aynı (camelCase); 4f-1'deki alanlar aynen korunur.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Replay Create(MatchId id, int gameNumber, TeamSlot blueTeam, MatchInput input, MatchResult result, MatchPlans plans) =>
        new(Replay.CurrentVersion, JsonSerializer.SerializeToUtf8Bytes(
            MatchDto.Of(id, gameNumber, blueTeam, result, plans, TrackDto.Of(MatchEngine.Tracks(input, result.Events, result.Events[^1].T))), Json));

    /// <summary>
    /// Oynanmakta olan maçın karar anına kadarki belgesi (DESIGN.md §4.10 ②, MatchProgress olayı). Saklanmaz: her karar
    /// anında yeniden üretilir. Planlar, sonuç ve karne yok (rakibin planı maç sonunda görünür).
    /// </summary>
    public static LiveReplay CreateLive(int gameNumber, TeamSlot blueTeam, MatchInput input, MatchProgress progress, DecisionPoint pending) =>
        new(gameNumber, JsonSerializer.SerializeToUtf8Bytes(
            LiveMatchDto.Of(gameNumber, blueTeam, progress, pending, TrackDto.Of(MatchEngine.Tracks(input, progress.Events, pending.T))), Json));
}

/// <summary>Oynanmakta olan maçın karar anına kadarki belgesi: UTF-8 JSON (camelCase).</summary>
public sealed record LiveReplay(int GameNumber, ReadOnlyMemory<byte> Json);

/// <param name="Decision">Oynatmanın durduğu karar anı; durum (son an, kim seçti) lobi durumunda.</param>
internal sealed record LiveMatchDto(
    int Version, int GameNumber, string BlueTeam, object[] Events, GoldFrameDto[] GoldFrames, DecisionDto Decision,
    Dictionary<string, object[][]> Tracks)
{
    public static LiveMatchDto Of(int gameNumber, TeamSlot blueTeam, MatchProgress progress, DecisionPoint pending,
        Dictionary<string, object[][]> tracks) => new(
        Replay.CurrentVersion,
        gameNumber,
        blueTeam.ToString(),
        [.. progress.Events.Select(MatchDto.Event)],
        [.. progress.GoldFrames.Select(GoldFrameDto.Of)],
        new DecisionDto(pending.Index, EngineNames.DecisionKind(pending.Kind), pending.T, pending.FightT,
            pending.Objective is { } objective ? EngineNames.Objective(objective) : null,
            [.. Decisions.Options(pending.Kind).Select(EngineNames.DecisionOption)],
            pending.Decider is { } decider ? EngineNames.Side(decider) : null),
        tracks);
}

/// <summary>
/// İz (DESIGN.md §17.8): şampiyon → adımlar, her adım [t0, t1, from, to, f0, f1] (dizi: belge küçük kalsın).
/// t oyun saniyesi (0,1 hassasiyet), from / to yürüme grafiğinin düğümleri (data/map-graph.json), f kenar üstünde oran
/// (0 from, 1 to; 0,001 hassasiyet). t0 = t1 ve from = to: ışınlanma (doğma, recall).
/// </summary>
internal static class TrackDto
{
    public static Dictionary<string, object[][]> Of(IReadOnlyDictionary<string, IReadOnlyList<Engine.Movement.TrackStep>> tracks) =>
        tracks.ToDictionary(kv => kv.Key, kv => kv.Value
            .Select(s => new object[] { Math.Round(s.T0, 1), Math.Round(s.T1, 1), s.From, s.To, Math.Round(s.F0, 3), Math.Round(s.F1, 3) })
            .ToArray());
}

/// <param name="Objective">Objektif kararıysa objektif; geç oyun kararında null.</param>
/// <param name="Decider">Tek taraflı kararda (savaş sonrası, ace; §8.64) seçen takım ("blue" / "red"); iki taraflıda null.</param>
internal sealed record DecisionDto(int Index, string Kind, double T, double FightT, string? Objective, string[] Options, string? Decider);

/// <param name="Version">Sözleşme sürümü (<see cref="Replay.CurrentVersion"/>): eski kayıtları istemci buna bakıp tanır.</param>
/// <param name="BlueTeam">Bu maçta mavi olan koltuk (A/B): istemci renkleri koltuğa bununla çevirir.</param>
/// <param name="Plans">İki takımın oyun planı ve draft'a uyumu (DESIGN.md §4.10; eklendi 2026-11-24, eski kayıtlarda yok).</param>
/// <param name="Tracks">Şampiyonların izi (DESIGN.md §17.8, sürüm 2'den beri; <see cref="TrackDto"/>).</param>
internal sealed record MatchDto(
    int Version, string Id, int GameNumber, string BlueTeam, MatchEndDto End, object[] Events, GoldFrameDto[] GoldFrames,
    ReportDto Report, PlansDto Plans, Dictionary<string, object[][]> Tracks)
{
    public static MatchDto Of(MatchId id, int gameNumber, TeamSlot blueTeam, MatchResult result, MatchPlans plans,
        Dictionary<string, object[][]> tracks)
    {
        return new MatchDto(
            Replay.CurrentVersion,
            id.Value,
            gameNumber,
            blueTeam.ToString(),
            new MatchEndDto(result.End.Minute, EngineNames.Side(result.End.Winner), EngineNames.EndKind(result.End.Kind),
                result.End.WinnerProbability),
            [.. result.Events.Select(Event)],
            [.. result.GoldFrames.Select(GoldFrameDto.Of)],
            ReportDto.Of(result.Report),
            new PlansDto(new PlanDto(PlanNames.Plan(plans.Blue), PlanNames.Fit(plans.BlueFit)),
                new PlanDto(PlanNames.Plan(plans.Red), PlanNames.Fit(plans.RedFit))),
            tracks);
    }

    // Her olay: type + t (oyun saniyesi) + text (boşsa log'a yazılmaz, sadece haritayı yönlendirir) + kendi alanları.
    internal static object Event(MatchEvent e) => e switch
    {
        KillEvent k => new
        {
            type = "kill", t = k.T, text = k.Text, side = EngineNames.Side(k.Side), killer = k.KillerId,
            victim = k.VictimId, until = k.Until, lane = EngineNames.Lane(k.Lane), bounty = k.Bounty,
        },
        TowerEvent w => new
        {
            type = "tower", t = w.T, text = w.Text, side = EngineNames.Side(w.Side), lane = EngineNames.Lane(w.Lane),
            tier = w.Tier,
        },
        PlateEvent p => new { type = "plate", t = p.T, text = p.Text, side = EngineNames.Side(p.Side), lane = EngineNames.Lane(p.Lane) },
        CsEvent c => new { type = "cs", t = c.T, text = c.Text, side = EngineNames.Side(c.Side), lane = EngineNames.Lane(c.Lane) },
        SurpriseEvent s => new { type = "surprise", t = s.T, text = s.Text, side = EngineNames.Side(s.Side), lane = EngineNames.Lane(s.Lane) },
        GankFailEvent g => new { type = "gankfail", t = g.T, text = g.Text, side = EngineNames.Side(g.Side), lane = EngineNames.Lane(g.Lane) },
        MoveEvent m => new
        {
            type = "move", t = m.T, text = m.Text, participants = m.ParticipantIds, lane = EngineNames.Lane(m.Lane),
            river = EngineNames.River(m.River), lead = m.Lead, tail = m.Tail,
        },
        SkirmishEvent s => new
        {
            type = "skirmish", t = s.T, text = s.Text, side = EngineNames.Side(s.Side), probability = s.Probability,
            river = EngineNames.River(s.River), blueCount = s.BlueCount, redCount = s.RedCount,
        },
        ObjectiveEvent o => new
        {
            type = "objective", t = o.T, text = o.Text, objective = EngineNames.Objective(o.Objective),
            side = EngineNames.Side(o.Side), probability = o.Probability, contested = o.Contested,
        },
        // Karar anı (DESIGN.md §4.10 ②): iki takımın seçimi, replay'de açık.
        DecisionEvent d => new
        {
            type = "decision", t = d.T, text = d.Text, index = d.Index, kind = EngineNames.DecisionKind(d.Kind),
            objective = d.Objective is { } objective ? EngineNames.Objective(objective) : null, blue = EngineNames.DecisionOption(d.Blue),
            red = EngineNames.DecisionOption(d.Red),
        },
        InvadeEvent i => new
        {
            type = "invade", t = i.T, text = i.Text, side = EngineNames.Side(i.Side), camp = EngineNames.Camp(i.Camp),
            invaders = i.InvaderIds, defenders = i.DefenderIds, stolen = i.Stolen, probability = i.Probability,
            lead = i.Lead, tail = i.Tail,
        },
        SiegeEvent s => new
        {
            type = "siege", t = s.T, text = s.Text, side = EngineNames.Side(s.Side), lead = s.Lead, tail = s.Tail,
            lane = EngineNames.Lane(s.Lane),
        },
        // Harita düzeni (DESIGN.md §4.11): posts takım sırasıyla koridor, null = ormanında.
        LayoutEvent l => new
        {
            type = "layout", t = l.T, text = l.Text, side = EngineNames.Side(l.Side), layout = EngineNames.Layout(l.Layout),
            posts = l.Posts.Select(EngineNames.Lane).ToArray(),
        },
        SplitEvent s => new
        {
            type = "split", t = s.T, text = s.Text, side = EngineNames.Side(s.Side), lane = EngineNames.Lane(s.Lane),
            splitter = s.SplitterId, answerer = s.AnswererId,
        },
        // Yakalanma (DESIGN.md §4.11 D): yer ya koridor (lane) ya da bir takımın ormanında kamp (jungle + camp).
        CatchEvent c => new
        {
            type = "catch", t = c.T, text = c.Text, side = EngineNames.Side(c.Side), victim = c.VictimId,
            hunters = c.HunterIds, helpers = c.HelperIds, lane = EngineNames.Lane(c.Lane),
            jungle = c.Jungle is { } j ? EngineNames.Side(j) : null, camp = c.Camp is { } camp ? EngineNames.Camp(camp) : null,
            probability = c.Probability, lead = c.Lead, tail = c.Tail,
        },
        FlankEvent f => new
        {
            type = "flank", t = f.T, text = f.Text, side = EngineNames.Side(f.Side), objective = EngineNames.Objective(f.Objective),
            flankers = f.FlankerIds,
        },
        DragonSoulEvent d => new { type = "dragonSoul", t = d.T, text = d.Text, side = EngineNames.Side(d.Side) },
        ThrowEvent w => new { type = "throw", t = w.T, text = w.Text, side = EngineNames.Side(w.Side), probability = w.Probability },
        NexusEvent n => new { type = "nexus", t = n.T, text = n.Text, side = EngineNames.Side(n.Side), probability = n.Probability },
        // Yeni olay tipi sessizce kaybolmasın: sözleşmeye bilinçli eklenir.
        _ => throw new InvalidOperationException($"Sözleşmede olmayan olay tipi: {e.GetType().Name}"),
    };
}

internal sealed record MatchEndDto(int Minute, string Winner, string Kind, double WinnerProbability);

internal sealed record PlansDto(PlanDto Blue, PlanDto Red);

internal sealed record PlanDto(string Plan, string Fit);

internal sealed record GoldFrameDto(int Minute, ChampionGoldDto[] Champions)
{
    public static GoldFrameDto Of(GoldFrame f) =>
        new(f.Minute, [.. f.Champions.Select(c => new ChampionGoldDto(c.ChampionId, EngineNames.Side(c.Side), c.Gold, c.Cs))]);
}

internal sealed record ChampionGoldDto(string Champion, string Side, int Gold, int Cs);

/// <summary>Draft karnesi (DESIGN.md §16.11): etkili kurallar, hiper taşıyıcılar, altın kaynakları, rol dışı kumarlar.</summary>
internal sealed record ReportDto(RuleDto[] Rules, CarryDto[] Carries, TeamGoldDto Blue, TeamGoldDto Red, OffRoleDto[] OffRoles)
{
    public static ReportDto Of(DraftReport report) => new(
        [.. report.Rules.Select(r => new RuleDto(r.Rule, EngineNames.Side(r.Side), EngineNames.Context(r.Context),
            r.ChampionId, r.Count, r.Impact, r.Text))],
        [.. report.Carries.Select(c => new CarryDto(c.ChampionId, EngineNames.Side(c.Side), c.Minute, c.PotentialShare, c.Text))],
        TeamGoldDto.Of(report.Blue),
        TeamGoldDto.Of(report.Red),
        [.. report.OffRoles.Select(o => new OffRoleDto(o.ChampionId, EngineNames.Side(o.Side), EngineNames.Role(o.Role),
            o.Penalty, o.GoldDiff, o.Text))]);
}

internal sealed record RuleDto(string Rule, string Side, string Context, string Champion, int Count, double Impact, string Text);

internal sealed record CarryDto(string Champion, string Side, int Minute, double PotentialShare, string Text);

internal sealed record OffRoleDto(string Champion, string Side, string Role, double Penalty, int GoldDiff, string Text);

internal sealed record TeamGoldDto(
    int Passive, int Farm, int SupportItem, int Kill, int Bounty, int Assist, int Plate, int Tower, int Objective, int Total)
{
    public static TeamGoldDto Of(TeamGoldReport g) =>
        new(g.Passive, g.Farm, g.SupportItem, g.Kill, g.Bounty, g.Assist, g.Plate, g.Tower, g.Objective, g.Total);
}

/// <summary>Motor değerleri ↔ sözleşmedeki adlar (Domain'inkiler LobbyDtos.Names'te).</summary>
internal static class EngineNames
{
    public static string Side(TeamSide side) => side == TeamSide.Blue ? "blue" : "red";

    public static string? Lane(Lane? lane) => lane switch
    {
        Engine.Lane.Top => "top",
        Engine.Lane.Mid => "mid",
        Engine.Lane.Bot => "bot",
        null => null,
        _ => throw new ArgumentOutOfRangeException(nameof(lane), lane, null),
    };

    public static string? River(RiverSide? river) => river switch
    {
        RiverSide.Top => "top",
        RiverSide.Bottom => "bottom",
        null => null,
        _ => throw new ArgumentOutOfRangeException(nameof(river), river, null),
    };

    public static string Objective(Objective objective) => objective switch
    {
        Engine.Events.Objective.Dragon => "dragon",
        Engine.Events.Objective.Herald => "herald",
        Engine.Events.Objective.Baron => "baron",
        Engine.Events.Objective.Elder => "elder",
        Engine.Events.Objective.FinalFight => "finalFight",
        _ => throw new ArgumentOutOfRangeException(nameof(objective), objective, null),
    };

    public static string Layout(MapLayout layout) => layout switch
    {
        MapLayout.Lanes => "lanes",
        MapLayout.Group => "group",
        MapLayout.OneFour => "oneFour",
        MapLayout.OneThreeOne => "oneThreeOne",
        _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, null),
    };

    public static string Camp(JungleCamp camp) => camp switch
    {
        JungleCamp.Raptors => "raptors",
        JungleCamp.Wolves => "wolves",
        JungleCamp.Krugs => "krugs",
        _ => throw new ArgumentOutOfRangeException(nameof(camp), camp, null),
    };

    public static string EndKind(MatchEndKind kind) => kind == MatchEndKind.Siege ? "siege" : "finalFight";

    // Karar adları Domain'deki hub sözleşmesiyle aynı (DecisionNames).
    public static string DecisionKind(DecisionKind kind) => kind switch
    {
        Engine.DecisionKind.Dragon => "dragon",
        Engine.DecisionKind.LateGame => "lateGame",
        Engine.DecisionKind.Chase => "chase",
        Engine.DecisionKind.Ace => "ace",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static string DecisionOption(DecisionOption option) => option switch
    {
        Engine.DecisionOption.Fight => "fight",
        Engine.DecisionOption.Trade => "trade",
        Engine.DecisionOption.Split => "split",
        Engine.DecisionOption.Group => "group",
        Engine.DecisionOption.Chase => "chase",
        Engine.DecisionOption.Push => "push",
        Engine.DecisionOption.Finish => "finish",
        Engine.DecisionOption.Reset => "reset",
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, null),
    };

    // Yuva adları Domain'deki swap sözleşmesiyle aynı (LobbyDtos.Names.ParseRole).
    public static string Role(ChampionRole role) => role switch
    {
        ChampionRole.Top => "top",
        ChampionRole.Jungle => "jungle",
        ChampionRole.Mid => "mid",
        ChampionRole.Bot => "bot",
        ChampionRole.Support => "support",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    public static string Context(RuleContext context) => context switch
    {
        RuleContext.TopLane => "topLane",
        RuleContext.MidLane => "midLane",
        RuleContext.BotLane => "botLane",
        RuleContext.Gank => "gank",
        RuleContext.Skirmish => "skirmish",
        RuleContext.Objective => "objective",
        RuleContext.Siege => "siege",
        RuleContext.FinalFight => "finalFight",
        _ => throw new ArgumentOutOfRangeException(nameof(context), context, null),
    };
}
