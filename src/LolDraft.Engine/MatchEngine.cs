using LolDraft.Engine.Simulation;

namespace LolDraft.Engine;

/// <summary>Simülatör sınıfı internal kalsın diye dışarıya sadece bu fabrika açılır.</summary>
public static class MatchEngine
{
    /// <param name="matchups">Koridor eşleşmeleri (data/matchups.json); verilmezse yok (bütün ikililer nötr).</param>
    public static IMatchSimulator CreateSimulator(Matchups? matchups = null) => new MatchSimulator(matchups ?? Matchups.None);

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
}
