namespace LolDraft.Engine;

public sealed record MatchInput
{
    /// <param name="bluePlan">Mavi'nin oyun planı (DESIGN.md §4.10); seçmeyen Dengeli oynar.</param>
    /// <param name="redPlan">Kırmızı'nın oyun planı.</param>
    /// <param name="decisions">
    /// Karar anlarının cevapları, karar sırasıyla (DESIGN.md §4.10 ②). Listede olmayan karar planın varsayılanını oynar
    /// (<see cref="IMatchSimulator.Simulate"/>) ya da simülasyon orada durur (<see cref="IMatchSimulator.Play"/>).
    /// </param>
    public MatchInput(
        TeamDraft blue, TeamDraft red, Seed seed, GamePlan bluePlan = GamePlan.Balanced, GamePlan redPlan = GamePlan.Balanced,
        IReadOnlyList<DecisionAnswer>? decisions = null)
    {
        ArgumentNullException.ThrowIfNull(blue);
        ArgumentNullException.ThrowIfNull(red);

        var blueIds = blue.Champions.Select(c => c.Id).ToHashSet();
        if (red.Champions.Any(c => blueIds.Contains(c.Id)))
            throw new ArgumentException("Bir şampiyon iki takımda birden olamaz.", nameof(red));

        if (!Enum.IsDefined(bluePlan))
            throw new ArgumentOutOfRangeException(nameof(bluePlan), bluePlan, "Bilinmeyen plan.");
        if (!Enum.IsDefined(redPlan))
            throw new ArgumentOutOfRangeException(nameof(redPlan), redPlan, "Bilinmeyen plan.");
        if (decisions?.Any(d => d is null || !Enum.IsDefined(d.Blue) || !Enum.IsDefined(d.Red)) == true)
            throw new ArgumentException("Bilinmeyen karar seçeneği.", nameof(decisions));

        Blue = blue;
        Red = red;
        Seed = seed;
        BluePlan = bluePlan;
        RedPlan = redPlan;
        // Kopya: dışarıdaki liste sonradan değişse de girdi aynı kalır (aynı girdi aynı maç).
        Decisions = decisions is null ? [] : [.. decisions];
    }

    public TeamDraft Blue { get; }
    public TeamDraft Red { get; }
    public Seed Seed { get; }
    public GamePlan BluePlan { get; }
    public GamePlan RedPlan { get; }
    public IReadOnlyList<DecisionAnswer> Decisions { get; }
}
