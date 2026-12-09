using LolDraft.Engine.Map;

namespace LolDraft.Engine.Movement;

/// <summary>Kenar üstünde bir yer: <see cref="From"/>'dan <see cref="To"/>'ya oranı <see cref="F"/>. Düğümde: From = To ya da oran 0 / 1.</summary>
internal readonly record struct Place(int From, int To, double F)
{
    public bool AtNode => From == To || F <= 0 || F >= 1;
    public int Node => F >= 1 ? To : From;
}

/// <summary>
/// Tek şampiyonun izi (DESIGN.md §17.4): adımlar ve üstlerinde işlemler. Yürüyüş grafikte takım kuralıyla; yeni yürüyüş
/// eskisini o anda keser (kenarın ortasındaysa ileri ya da geri, hangisi kısaysa). Zar yok.
/// Yol, yürüyüşün anında ayakta olan rakip kulelere göre (<paramref name="standing"/>, MapGraph kule kuralı): kule
/// yürüyüş sürerken düşse de yol değişmez (bir sonraki yürüyüşte açılır).
/// </summary>
/// <param name="standing">O an rakibin ayaktaki kuleleri (MapGraph.TowerBit maskesi).</param>
internal sealed class Walker(MapGraph graph, TeamSide side, int spawn, Func<int> standing)
{
    private readonly List<TrackStep> _steps = [new TrackStep(0, 0, graph.Nodes[spawn].Id, graph.Nodes[spawn].Id, 0, 0)];

    public IReadOnlyList<TrackStep> Steps => _steps;

    /// <summary>Planın son adımının bittiği an (yürüyorsa varış, bekliyorsa son varış).</summary>
    public double EndT => _steps[^1].T1;

    /// <summary>t anındaki yer.</summary>
    public Place PlaceAt(double t)
    {
        int lo = 0, hi = _steps.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (_steps[mid].T0 <= t)
                lo = mid;
            else
                hi = mid - 1;
        }

        var s = _steps[lo];
        var f = t >= s.T1 || s.T1 <= s.T0 ? s.F1 : s.F0 + (s.F1 - s.F0) * (t - s.T0) / (s.T1 - s.T0);
        return new Place(graph[s.From].Index, graph[s.To].Index, f);
    }

    /// <summary>t anında bir düğümde duruyorsa o düğüm (yürüyorsa null).</summary>
    public int? NodeAt(double t)
    {
        if (t < EndT)
            return null;
        var place = PlaceAt(t);
        return place.AtNode ? place.Node : null;
    }

    /// <summary>t'den sonraki planları at, t anında yürüyen adımı orada kes.</summary>
    public void Cut(double t)
    {
        while (_steps.Count > 1 && _steps[^1].T0 > t)
            _steps.RemoveAt(_steps.Count - 1);
        var last = _steps[^1];
        if (last.T1 > t && last.T1 > last.T0)
        {
            var f = last.F0 + (last.F1 - last.F0) * (t - last.T0) / (last.T1 - last.T0);
            _steps[^1] = last with { T1 = t, F1 = f };
        }
    }

    public void Teleport(double t, int node) =>
        _steps.Add(new TrackStep(t, t, graph.Nodes[node].Id, graph.Nodes[node].Id, 0, 0));

    /// <summary>t anındaki yerden düğüme yürüme süresi (sn).</summary>
    public double Travel(double t, int to) => Travel(PlaceAt(t), to);

    public double Travel(Place place, int to)
    {
        var towers = standing();
        return Options(place).Min(o => o.Seconds + graph.Seconds(side, o.Node, to, towers));
    }

    /// <summary>t anında kes ve düğüme yürü; varış anını döndürür.</summary>
    public double Walk(double t, int to)
    {
        Cut(t);
        var from = PlaceAt(t);
        var towers = standing();
        var best = Options(from).MinBy(o => o.Seconds + graph.Seconds(side, o.Node, to, towers));
        if (best.First is { } first)
        {
            var d = (1 - first.F0) * EdgeSeconds(first.From, first.To);
            _steps.Add(new TrackStep(t, t + d, graph.Nodes[first.From].Id, graph.Nodes[first.To].Id, first.F0, 1));
            t += d;
        }

        var route = graph.Route(side, best.Node, to, towers);
        for (var k = 1; k < route.Count; k++)
        {
            var d = EdgeSeconds(route[k - 1], route[k]);
            _steps.Add(new TrackStep(t, t + d, graph.Nodes[route[k - 1]].Id, graph.Nodes[route[k]].Id, 0, 1));
            t += d;
        }

        return t;
    }

    // Kenar ortasındaki yerden düğüme çıkış seçenekleri: (varılan düğüm, oraya süre, ilk adım).
    private IEnumerable<(int Node, double Seconds, (int From, int To, double F0)? First)> Options(Place place)
    {
        if (place.AtNode)
        {
            yield return (place.Node, 0, null);
            yield break;
        }

        var w = EdgeSeconds(place.From, place.To);
        yield return (place.To, (1 - place.F) * w, (place.From, place.To, place.F));
        yield return (place.From, place.F * w, (place.To, place.From, 1 - place.F));
    }

    private double EdgeSeconds(int a, int b) => graph.Edges[graph.EdgeBetween(a, b)].Seconds;
}
