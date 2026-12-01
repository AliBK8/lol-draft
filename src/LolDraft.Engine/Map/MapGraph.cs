using System.Text.Json;

namespace LolDraft.Engine.Map;

/// <summary>Grafiğin düğümü (DESIGN.md §17.3). <see cref="Side"/>: düğümün tarafı (kule, kamp, kule arası, üs); nehir, çukur, koridor ortası tarafsız.</summary>
/// <param name="Base">Düğüm bu tarafın üs bölgesinde (üs, mid üs kulesi): rakip buradan devam edemez.</param>
internal sealed record MapNode(int Index, string Id, double X, double Y, string Kind, TeamSide? Side, TeamSide? Base);

/// <summary>İki düğüm arası yürüme (oyun sn). <see cref="Base"/>: kenar o tarafın üssünden geçer.</summary>
internal sealed record MapEdge(int A, int B, double Seconds, TeamSide? Base);

/// <summary>
/// Yürüme grafiği (DESIGN.md §17.3, `data/map-graph.json`, `npm run mapgraph` üretir). Motorla ekranın ortak haritası:
/// motor kenarın süresini, ekran çizgisini okur. Dosya motor derlemesine gömülü (dosya sistemi bilmez, saf kalır).
///
/// Rakip üs kuralı: bir takım rakibin üs düğümünden devam edemez, rakip üsten geçen kenara giremez. İstisna: hedef
/// rakibin üs bölgesinde ya da inhibitör kulesindeyse (kuşatma) ya da yürüyüş rakip üsten başlıyorsa (kuşatmadan dönüş).
/// Bu yüzden her takım için iki tablo var: sıradan (kurallı) ve kuşatma (serbest). Hangisinin kullanılacağını hedef seçer.
/// Örnek: kırmızı ADC mavi bot dış kulesinde, hedef Herald çukuru → sıradan tablo: bot nehri → mid → üst nehir, ~38 sn.
/// </summary>
internal sealed class MapGraph
{
    private const string ResourceName = "LolDraft.Engine.map-graph.json";

    private static readonly Lazy<MapGraph> Lazy = new(Load);

    /// <summary>Gömülü dosyadan okunan grafik (süreç başına bir kez).</summary>
    public static MapGraph Default => Lazy.Value;

    private readonly Dictionary<string, MapNode> _byId;
    private readonly List<(int To, int Edge)>[] _adjacent;
    // [taraf, serbest mi][kaynak][hedef]: en kısa süre ve hedefe giden yolda kaynaktan sonraki ilk düğüm.
    private readonly double[,][][] _seconds = new double[2, 2][][];
    private readonly int[,][][] _next = new int[2, 2][][];

    public IReadOnlyList<MapNode> Nodes { get; }
    public IReadOnlyList<MapEdge> Edges { get; }

    public MapGraph(IReadOnlyList<MapNode> nodes, IReadOnlyList<MapEdge> edges)
    {
        Nodes = nodes;
        Edges = edges;
        _byId = nodes.ToDictionary(n => n.Id);
        _adjacent = [.. nodes.Select(_ => new List<(int, int)>())];
        for (var e = 0; e < edges.Count; e++)
        {
            _adjacent[edges[e].A].Add((edges[e].B, e));
            _adjacent[edges[e].B].Add((edges[e].A, e));
        }

        foreach (var side in (TeamSide[])[TeamSide.Blue, TeamSide.Red])
        {
            foreach (var free in (bool[])[false, true])
            {
                var seconds = new double[nodes.Count][];
                var next = new int[nodes.Count][];
                for (var s = 0; s < nodes.Count; s++)
                    (seconds[s], next[s]) = Search(s, side, free);
                _seconds[(int)side, free ? 1 : 0] = seconds;
                _next[(int)side, free ? 1 : 0] = next;
            }
        }
    }

    public MapNode this[string id] => _byId.TryGetValue(id, out var node) ? node : throw new KeyNotFoundException($"Grafikte düğüm yok: {id}");

    /// <summary>Kenarın indeksi (iki yönde de); yoksa -1.</summary>
    public int EdgeBetween(int a, int b)
    {
        foreach (var (to, edge) in _adjacent[a])
        {
            if (to == b)
                return edge;
        }

        return -1;
    }

    /// <summary><paramref name="side"/> takımından birinin <paramref name="from"/>'dan <paramref name="to"/>'ya yürüme süresi (sn).</summary>
    public double Seconds(TeamSide side, int from, int to) => _seconds[(int)side, Free(side, from, to) ? 1 : 0][from][to];

    /// <summary>Yol: uçlar dahil düğümler (<paramref name="from"/> = <paramref name="to"/> ise tek düğüm).</summary>
    public IReadOnlyList<int> Route(TeamSide side, int from, int to)
    {
        var next = _next[(int)side, Free(side, from, to) ? 1 : 0];
        var path = new List<int> { from };
        for (var u = from; u != to;)
        {
            u = next[u][to];
            path.Add(u);
        }

        return path;
    }

    // Serbest tablo: hedef rakibin üssünde / inhibitör kulesinde (kuşatma) ya da yürüyüş rakip üsten başlıyor.
    private bool Free(TeamSide side, int from, int to)
    {
        var enemy = side.Opponent();
        return InEnemyBase(enemy, Nodes[from]) || InEnemyBase(enemy, Nodes[to]);
    }

    private static bool InEnemyBase(TeamSide enemy, MapNode node) =>
        node.Base == enemy || (node.Side == enemy && node.Kind == "tower" && node.Id.EndsWith("-2", StringComparison.Ordinal));

    /// <summary>Kaynaktan Dijkstra: süreler ve her hedef için kaynaktan sonraki ilk düğüm.</summary>
    private (double[] Seconds, int[] Next) Search(int source, TeamSide side, bool free)
    {
        var enemy = side.Opponent();
        var n = Nodes.Count;
        var seconds = Enumerable.Repeat(double.PositiveInfinity, n).ToArray();
        var first = Enumerable.Repeat(-1, n).ToArray();
        var done = new bool[n];
        seconds[source] = 0;
        first[source] = source;
        var queue = new PriorityQueue<int, double>();
        queue.Enqueue(source, 0);
        while (queue.TryDequeue(out var u, out var d))
        {
            if (done[u])
                continue;
            done[u] = true;
            // Kurallı tabloda rakibin üs düğümüne varılabilir ama oradan devam edilmez.
            if (!free && u != source && Nodes[u].Base == enemy)
                continue;
            foreach (var (v, e) in _adjacent[u])
            {
                if (!free && Edges[e].Base == enemy)
                    continue;
                var nd = d + Edges[e].Seconds;
                if (nd < seconds[v])
                {
                    seconds[v] = nd;
                    first[v] = u == source ? v : first[u];
                    queue.Enqueue(v, nd);
                }
            }
        }

        return (seconds, first);
    }

    private static MapGraph Load()
    {
        using var stream = typeof(MapGraph).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Gömülü grafik yok: {ResourceName}");
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        var nodes = new List<MapNode>();
        foreach (var n in root.GetProperty("nodes").EnumerateArray())
        {
            nodes.Add(new MapNode(nodes.Count, n.GetProperty("id").GetString()!, n.GetProperty("x").GetDouble(), n.GetProperty("y").GetDouble(),
                n.GetProperty("kind").GetString()!, SideOf(n, "side"), SideOf(n, "base")));
        }

        var index = nodes.ToDictionary(n => n.Id, n => n.Index);
        var edges = root.GetProperty("edges").EnumerateArray()
            .Select(e => new MapEdge(index[e.GetProperty("a").GetString()!], index[e.GetProperty("b").GetString()!],
                e.GetProperty("seconds").GetDouble(), SideOf(e, "base")))
            .ToList();
        return new MapGraph(nodes, edges);
    }

    private static TeamSide? SideOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? value.GetString() switch
        {
            "blue" => TeamSide.Blue,
            "red" => TeamSide.Red,
            var other => throw new InvalidOperationException($"Bilinmeyen taraf: {other}"),
        } : null;
}
