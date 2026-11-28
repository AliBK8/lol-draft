using LolDraft.Domain;
using LolDraft.Engine;

namespace LolDraft.Application.Matches;

/// <summary>
/// Karar anlarının sözleşmedeki adları (lobi durumu, hub, replay aynı adları kullanır) ve Domain ↔ motor çevirisi
/// (DESIGN.md §4.10 ②, §8.3: Domain motoru bilmez).
/// </summary>
public static class DecisionNames
{
    public static string Kind(MatchDecisionKind kind) => kind switch
    {
        MatchDecisionKind.Dragon => "dragon",
        MatchDecisionKind.LateGame => "lateGame",
        MatchDecisionKind.Chase => "chase",
        MatchDecisionKind.Ace => "ace",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static string Option(MatchDecisionOption option) => option switch
    {
        MatchDecisionOption.Fight => "fight",
        MatchDecisionOption.Trade => "trade",
        MatchDecisionOption.Split => "split",
        MatchDecisionOption.Group => "group",
        MatchDecisionOption.Chase => "chase",
        MatchDecisionOption.Push => "push",
        MatchDecisionOption.Finish => "finish",
        MatchDecisionOption.Reset => "reset",
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, null),
    };

    public static MatchDecisionOption? ParseOption(string? value) =>
        Enum.GetValues<MatchDecisionOption>().Select(o => (MatchDecisionOption?)o).FirstOrDefault(o => Option(o!.Value) == value);

    // Adlar iki tarafta aynı; yeni tür ya da seçenek iki yere bilinçli eklenir (eksik eşleme sessizce başka seçenek olmasın).
    internal static DecisionOption ToEngine(MatchDecisionOption option) => option switch
    {
        MatchDecisionOption.Fight => DecisionOption.Fight,
        MatchDecisionOption.Trade => DecisionOption.Trade,
        MatchDecisionOption.Split => DecisionOption.Split,
        MatchDecisionOption.Group => DecisionOption.Group,
        MatchDecisionOption.Chase => DecisionOption.Chase,
        MatchDecisionOption.Push => DecisionOption.Push,
        MatchDecisionOption.Finish => DecisionOption.Finish,
        MatchDecisionOption.Reset => DecisionOption.Reset,
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, null),
    };

    internal static MatchDecisionOption FromEngine(DecisionOption option) => option switch
    {
        DecisionOption.Fight => MatchDecisionOption.Fight,
        DecisionOption.Trade => MatchDecisionOption.Trade,
        DecisionOption.Split => MatchDecisionOption.Split,
        DecisionOption.Group => MatchDecisionOption.Group,
        DecisionOption.Chase => MatchDecisionOption.Chase,
        DecisionOption.Push => MatchDecisionOption.Push,
        DecisionOption.Finish => MatchDecisionOption.Finish,
        DecisionOption.Reset => MatchDecisionOption.Reset,
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, null),
    };

    internal static MatchDecisionKind FromEngine(DecisionKind kind) => kind switch
    {
        DecisionKind.Dragon => MatchDecisionKind.Dragon,
        DecisionKind.LateGame => MatchDecisionKind.LateGame,
        DecisionKind.Chase => MatchDecisionKind.Chase,
        DecisionKind.Ace => MatchDecisionKind.Ace,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    internal static DecisionAnswer ToEngine(MatchDecisionAnswer answer) => new(ToEngine(answer.Blue), ToEngine(answer.Red));
}
