using LolDraft.Engine.Events;
using LolDraft.Engine.Movement;
using LolDraft.Engine.Simulation;

namespace LolDraft.Engine;

/// <summary>Simülatör sınıfı internal kalsın diye dışarıya sadece bu fabrika açılır.</summary>
public static class MatchEngine
{
    public static IMatchSimulator CreateSimulator() => new MatchSimulator();

    /// <summary>
    /// Şampiyonun bu yuvadaki rol dışı cezası (0 = kendi rolünde; DESIGN.md §16.8). Arayüz swap'ta gösterir;
    /// tablo motorda tek kaynak kalsın diye istemciye hesaplanmış değer gider.
    /// </summary>
    public static double OffRolePenalty(ChampionProfile champion, ChampionRole slot) => OffRole.Penalty(champion, slot);

    /// <summary>
    /// Planın bu draft'a uyumu (DESIGN.md §4.10): kazancı uyana ×1,25, nötre ×1, uymayana ×0,75. Arayüz plan
    /// kartında gösterir; ölçüt motorda tek kaynak.
    /// </summary>
    public static PlanFit PlanFit(TeamDraft team, GamePlan plan)
    {
        ArgumentNullException.ThrowIfNull(team);
        return PlanFits.Of(team, plan);
    }

    /// <summary>
    /// Maçın izleri (DESIGN.md §17, konumlu simülasyonun 2. adımı): her şampiyonun haritadaki yürüyüşü, yürüme
    /// grafiğinin düğümleriyle. Olaylardan hesaplanır, sonuca girmez (denge ölçümü hesaplamaz; replay yazan çağırır).
    /// <paramref name="events"/>: <see cref="MatchProgress.Events"/> (biten maç ya da karar anına kadarki kısım).
    /// <paramref name="end"/>: izin bittiği oyun saniyesi (biten maçta Nexus, beklemede karar anı).
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<TrackStep>> Tracks(MatchInput input, IReadOnlyList<MatchEvent> events, double end)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(events);
        return Choreography.Tracks(input.Blue, input.Red, events, end);
    }
}
