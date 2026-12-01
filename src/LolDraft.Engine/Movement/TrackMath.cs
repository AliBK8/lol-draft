using LolDraft.Engine.Map;

namespace LolDraft.Engine.Movement;

/// <summary>İzden konum (DESIGN.md §17.4): t anında şampiyon nerede. Saf hesap, zar yok.</summary>
internal static class TrackMath
{
    /// <summary>
    /// t anındaki harita noktası (harita birimi, 600×600): t'yi içeren adımda kenarın düğümleri arasında oranla.
    /// Kenarın gerçek çizgisi değil düğümler arası düz çizgi: ölçüm (kim kime yakın) için yeter.
    /// </summary>
    public static (double X, double Y) PositionAt(MapGraph graph, IReadOnlyList<TrackStep> steps, double t)
    {
        // t0 ≤ t olan son adım (ikili arama).
        int lo = 0, hi = steps.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (steps[mid].T0 <= t)
                lo = mid;
            else
                hi = mid - 1;
        }

        var s = steps[lo];
        var f = t >= s.T1 || s.T1 <= s.T0 ? s.F1 : s.F0 + (s.F1 - s.F0) * Math.Max(0, t - s.T0) / (s.T1 - s.T0);
        var a = graph[s.From];
        var b = graph[s.To];
        return (a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    }
}
