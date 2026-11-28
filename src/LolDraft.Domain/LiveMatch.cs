namespace LolDraft.Domain;

/// <summary>Maç içi karar anının türü (DESIGN.md §4.10 ②). Domain motoru bilmez: Application motorunkine çevirir (adlar aynı).</summary>
public enum MatchDecisionKind
{
    Dragon,
    LateGame,

    /// <summary>Savaş sonrası (tek taraflı): kovala / kuleye dön.</summary>
    Chase,

    /// <summary>Ace sonrası (tek taraflı): bitir / reset.</summary>
    Ace,
}

/// <summary>Karar anında bir takımın seçeneği. Her tür kendi alt kümesini kabul eder (<see cref="MatchDecisions.Allows"/>).</summary>
public enum MatchDecisionOption
{
    Fight,
    Trade,
    Split,
    Group,
    Chase,
    Push,
    Finish,
    Reset,
}

/// <summary>Bir karar anında iki takımın seçimi.</summary>
public sealed record MatchDecisionAnswer(MatchDecisionOption Blue, MatchDecisionOption Red);

/// <summary>Karar türlerinin geçerli seçenekleri (motordaki tabloyla aynı; Application testi ikisini karşılaştırır).</summary>
public static class MatchDecisions
{
    public static bool Allows(MatchDecisionKind kind, MatchDecisionOption option) => kind switch
    {
        MatchDecisionKind.Dragon => option is MatchDecisionOption.Fight or MatchDecisionOption.Trade,
        MatchDecisionKind.LateGame => option is MatchDecisionOption.Split or MatchDecisionOption.Group,
        MatchDecisionKind.Chase => option is MatchDecisionOption.Chase or MatchDecisionOption.Push,
        MatchDecisionKind.Ace => option is MatchDecisionOption.Finish or MatchDecisionOption.Reset,
        _ => false,
    };
}

/// <summary>Karar anının hataları. Kodlar istemciyle sözleşmedir, değiştirilmez.</summary>
public static class DecisionErrors
{
    public static readonly Error NoDecision = new("no_decision", "Şu an cevap bekleyen bir karar yok.");
    public static readonly Error InvalidDecision = new("invalid_decision", "Bu karar için geçersiz seçenek.");
    public static readonly Error DecisionChosen = new("decision_chosen", "Seçim yapıldı, artık değiştirilemez.");
    public static readonly Error NotYourDecision = new("not_your_decision", "Bu kararı rakip veriyor.");
}

/// <summary>
/// Cevap bekleyen karar (DESIGN.md §4.10 ②): iki takım gizli ve eşzamanlı seçer; rakip sadece "seçti"yi görür.
/// Süre dolunca seçmeyen planının varsayılanını oynar (<see cref="Timeout"/>). Tek taraflı kararda (§8.64: savaş sonrası,
/// ace) sadece <see cref="Decider"/> seçer; diğer takımın cevabı baştan varsayılanı, seçmeye kalkarsa reddedilir.
/// </summary>
public sealed class PendingDecision
{
    private readonly Dictionary<Side, MatchDecisionOption> _choices = [];

    /// <param name="index">Kararın sırası (motorun karar listesindeki yeri).</param>
    /// <param name="gameSecond">Karar anı (oyun saniyesi): oynatma orada durur.</param>
    /// <param name="defaults">Seçmeyenin cevabı (planından).</param>
    /// <param name="deadline">Seçimin son anı (oynatmanın karar anına varacağı tahmini an + karar süresi).</param>
    /// <param name="decider">Tek taraflı kararda seçen takım; iki taraflıda null.</param>
    public PendingDecision(int index, MatchDecisionKind kind, double gameSecond, MatchDecisionAnswer defaults, Instant deadline,
        Side? decider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentNullException.ThrowIfNull(defaults);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Bilinmeyen karar türü.");
        if (!MatchDecisions.Allows(kind, defaults.Blue) || !MatchDecisions.Allows(kind, defaults.Red))
            throw new ArgumentException("Varsayılan cevap bu karar türünde geçersiz.", nameof(defaults));

        Index = index;
        Kind = kind;
        GameSecond = gameSecond;
        Defaults = defaults;
        Deadline = deadline;
        Decider = decider;
        if (decider is { } chooser)
        {
            var other = chooser == Side.Blue ? Side.Red : Side.Blue;
            _choices[other] = other == Side.Blue ? defaults.Blue : defaults.Red;
        }
    }

    public int Index { get; }
    public MatchDecisionKind Kind { get; }
    public double GameSecond { get; }
    public MatchDecisionAnswer Defaults { get; }
    public Instant Deadline { get; }

    /// <summary>Tek taraflı kararda seçen takım; iki taraflıda null.</summary>
    public Side? Decider { get; }

    public bool HasChosen(Side side) => _choices.ContainsKey(side);

    /// <summary>İki takım da seçti (ya da süre doldu): cevap hazır.</summary>
    public bool IsComplete => _choices.Count == 2;

    /// <summary>İki takımın cevabı; biri seçmediyse null.</summary>
    public MatchDecisionAnswer? Answer => IsComplete ? new MatchDecisionAnswer(_choices[Side.Blue], _choices[Side.Red]) : null;

    internal Result Choose(Side side, MatchDecisionOption option, Instant now)
    {
        if (now >= Deadline)
            return Result.Fail(DraftErrors.TurnExpired);
        if (!Enum.IsDefined(option) || !MatchDecisions.Allows(Kind, option))
            return Result.Fail(DecisionErrors.InvalidDecision);
        if (Decider is { } chooser && chooser != side)
            return Result.Fail(DecisionErrors.NotYourDecision);
        if (_choices.ContainsKey(side))
            return Result.Fail(DecisionErrors.DecisionChosen);

        _choices[side] = option;
        return Result.Ok();
    }

    /// <summary>Süre doldu: seçmeyen planının varsayılanını oynar. Bir şey değiştiyse true.</summary>
    internal bool Timeout(Instant now)
    {
        if (now < Deadline || IsComplete)
            return false;

        _choices.TryAdd(Side.Blue, Defaults.Blue);
        _choices.TryAdd(Side.Red, Defaults.Red);
        return true;
    }
}

/// <summary>
/// Oynanmakta olan maç (DESIGN.md §4.10 ②): draft bitti, maç karar anlarıyla parça parça oynanıyor. Ara durum saklanmaz:
/// seed ve cevaplanmış kararlar yeter, maç her seferinde baştan simüle edilir (aynı girdi aynı maç). Seed CSPRNG'den,
/// istemciye hiç gitmez (DESIGN.md §8.6).
/// </summary>
public sealed class LiveMatch
{
    private readonly List<MatchDecisionAnswer> _answers = [];

    internal LiveMatch(uint seed) => Seed = seed;

    public uint Seed { get; }

    /// <summary>Cevaplanmış kararlar, sırasıyla.</summary>
    public IReadOnlyList<MatchDecisionAnswer> Answers => _answers;

    public PendingDecision? Pending { get; private set; }

    /// <summary>Oynatmanın en son kaldığı oyun saniyesi (son kararın anı; başta 0): bir sonraki kararın süresi buradan.</summary>
    public double ResumeGameSecond { get; private set; }

    internal Result Ask(PendingDecision decision)
    {
        if (Pending is not null || decision.Index != _answers.Count)
            return Result.Fail(SeriesErrors.GameInProgress);

        Pending = decision;
        return Result.Ok();
    }

    // Cevabı kesinleştirir: listeye ekler, bekleyen karar kapanır. Oynatma bu andan sürer.
    internal Result Commit()
    {
        if (Pending?.Answer is not { } answer)
            return Result.Fail(DecisionErrors.NoDecision);

        _answers.Add(answer);
        ResumeGameSecond = Pending.GameSecond;
        Pending = null;
        return Result.Ok();
    }
}
