namespace LolDraft.Engine.Simulation;

/// <summary>
/// Durumsuz; her maç kendi <see cref="MatchRun"/> nesnesinde oynanır, böylece tek örnek paylaşılabilir.
/// Eşleşme tablosu salt okunur, bütün maçlarda ortak.
/// </summary>
internal sealed class MatchSimulator(Matchups matchups) : IMatchSimulator
{
    public MatchResult Simulate(MatchInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new MatchRun(input, interactive: false, matchups).Play().Result!;
    }

    public MatchProgress Play(MatchInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new MatchRun(input, interactive: true, matchups).Play();
    }
}
