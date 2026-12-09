using System.Collections.Concurrent;
using System.Text.Json;

namespace LolDraft.Engine.Map;

/// <summary>Grafiğin düğümü (DESIGN.md §17.3). <see cref="Side"/>: düğümün tarafı (kule, kamp, kule arası, üs); nehir, çukur, koridor ortası tarafsız.</summary>
/// <param name="Base">Düğüm bu tarafın üs bölgesinde (üs, mid üs kulesi): rakip buradan devam edemez.</param>
/// <param name="TowerBit">Kule düğümüyse kule maskesindeki biti (<see cref="MapGraph.TowerBit"/>), değilse -1.</param>
internal sealed record MapNode(int Index, string Id, double X, double Y, string Kind, TeamSide? Side, TeamSide? Base, int TowerBit);

/// <summary>
/// İki düğüm arası yürüme (oyun sn). <see cref="Base"/>: kenar o tarafın üssünden geçer. <see cref="Towers"/>: kenar
/// bu kulelerin (düğüm indeksi) menzilinden geçer.
/// </summary>
internal sealed record MapEdge(int A, int B, double Seconds, TeamSide? Base, IReadOnlyList<int> Towers);

/// <summary>
/// Yürüme grafiği (DESIGN.md §17.3, `data/map-graph.json`, `npm run mapgraph` üretir). Motorla ekranın ortak haritası:
/// motor kenarın süresini, ekran çizgisini okur. Dosya motor derlemesine gömülü (dosya sistemi bilmez, saf kalır).
///
/// Rakip üs kuralı: bir takım rakibin üs düğümünden devam edemez, rakip üsten geçen kenara giremez. İstisna: hedef
/// rakibin üs bölgesinde ya da inhibitör kulesindeyse (kuşatma) ya da yürüyüş rakip üsten başlıyorsa (kuşatmadan dönüş).
/// Bu yüzden her takım için iki tablo var: sıradan (kurallı) ve kuşatma (serbest). Hangisinin kullanılacağını hedef seçer.
/// Örnek: kırmızı ADC mavi bot dış kulesinde, hedef Herald çukuru → sıradan tablo: bot nehri → mid → üst nehir, ~38 sn.
///
/// Kule kuralı (iki tabloda da): ayaktaki rakip kule geçiş yolu değil. Kule düğümüne varılabilir (kuleye saldırı) ama
/// oradan devam edilmez; kulenin menzilinden geçen kenar (<see cref="MapEdge.Towers"/>) kapalı. Kule düşünce yol açılır.
/// Hangi kulelerin ayakta olduğu yürüyüşün anında verilir (<c>standing</c>: rakibin ayaktaki kulelerinin maskesi), tablolar
/// her maske için ilk sorulduğunda hesaplanır ve saklanır (51 düğüm: ucuz). Kuralla hiç yol kalmıyorsa
/// (beklenmez, güvenlik) kulesiz tabloya düşülür.
/// Örnek: mavi mid'de, hedef kırmızı kurtlar. Kırmızı mid dış kulesi ayaktayken yol kule dibinden değil nehirden
/// (mid-center → river-bot → red-wolves); kule düşünce eski kısa yol (red-mid-0 → red-mid-f1 → red-wolves) açılır.
/// </summary>
internal sealed class MapGraph
{
    private const string ResourceName = "LolDraft.Engine.map-graph.json";

    /// <summary>Kule kuralı yok (bütün rakip kuleler düşmüş gibi): eski tablolar.</summary>
    public const int NoTowers = 0;

    /// <summary>Rakibin dokuz kulesi de ayakta.</summary>
    public const int AllTowers = (1 << 9) - 1;

    private static readonly string[] LaneNames = ["top", "mid", "bot"];

    private static readonly Lazy<MapGraph> Lazy = new(Load);

    /// <summary>Gömülü dosyadan okunan grafik (süreç başına bir kez).</summary>
    public static MapGraph Default => Lazy.Value;

    /// <summary>Kule maskesinde (koridor, kademe) kulesinin biti: koridor × 3 + kademe (top, mid, bot; 0 dış, 1 iç, 2 inhibitör).</summary>
    public static int TowerBit(string lane, int tier) => Array.IndexOf(LaneNames, lane) * 3 + tier;

    // Bir tablo: [kaynak][hedef] en kısa süre ve hedefe giden yolda kaynaktan sonraki ilk düğüm.
    private sealed record Table(double[][] Seconds, int[][] Next);

    private readonly Dictionary<string, MapNode> _byId;
    private readonly List<(int To, int Edge)>[] _adjacent;
    // Anahtar: taraf, serbest mi, rakibin ayaktaki kuleleri. Denge aracı paralel koşar: eşzamanlı sözlük.
    private readonly ConcurrentDictionary<int, Table> _tables = new();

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
    /// <param name="standing">Rakibin ayaktaki kuleleri (<see cref="TowerBit"/> maskesi); <see cref="NoTowers"/>: kule kuralı yok.</param>
    public double Seconds(TeamSide side, int from, int to, int standing = NoTowers) => TableFor(side, from, to, standing).Seconds[from][to];

    /// <summary>Yol: uçlar dahil düğümler (<paramref name="from"/> = <paramref name="to"/> ise tek düğüm).</summary>
    public IReadOnlyList<int> Route(TeamSide side, int from, int to, int standing = NoTowers)
    {
        var next = TableFor(side, from, to, standing).Next;
        var path = new List<int> { from };
        for (var u = from; u != to;)
        {
            u = next[u][to];
            path.Add(u);
        }

        return path;
    }

    // Çiftin tablosu: kule kuralıyla yol varsa o, yoksa kulesiz (güvenlik; Seconds ve Route aynı tabloyu kullanır).
    private Table TableFor(TeamSide side, int from, int to, int standing)
    {
        var free = Free(side, from, to);
        var table = Get(side, free, standing & AllTowers);
        return double.IsPositiveInfinity(table.Seconds[from][to]) ? Get(side, free, NoTowers) : table;
    }

    private Table Get(TeamSide side, bool free, int standing) =>
        _tables.GetOrAdd(((int)side * 2 + (free ? 1 : 0)) << 9 | standing, _ => Build(side, free, standing));

    private Table Build(TeamSide side, bool free, int standing)
    {
        var seconds = new double[Nodes.Count][];
        var next = new int[Nodes.Count][];
        for (var s = 0; s < Nodes.Count; s++)
            (seconds[s], next[s]) = Search(s, side, free, standing);
        return new Table(seconds, next);
    }

    // Rakibin ayaktaki kulesi mi.
    private bool Standing(int node, TeamSide enemy, int standing) =>
        Nodes[node].Side == enemy && Nodes[node].TowerBit >= 0 && (standing >> Nodes[node].TowerBit & 1) != 0;

    // Serbest tablo: hedef rakibin üssünde / inhibitör kulesinde (kuşatma) ya da yürüyüş rakip üsten başlıyor.
    private bool Free(TeamSide side, int from, int to)
    {
        var enemy = side.Opponent();
        return InEnemyBase(enemy, Nodes[from]) || InEnemyBase(enemy, Nodes[to]);
    }

    private static bool InEnemyBase(TeamSide enemy, MapNode node) =>
        node.Base == enemy || (node.Side == enemy && node.Kind == "tower" && node.Id.EndsWith("-2", StringComparison.Ordinal));

    /// <summary>Kaynaktan Dijkstra: süreler ve her hedef için kaynaktan sonraki ilk düğüm.</summary>
    private (double[] Seconds, int[] Next) Search(int source, TeamSide side, bool free, int standing)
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
            // Kule kuralı: ayaktaki rakip kuleye varılabilir ama oradan devam edilmez (kaynak hariç: oradan dönüş).
            if (u != source && Standing(u, enemy, standing))
                continue;
            foreach (var (v, e) in _adjacent[u])
            {
                if (!free && Edges[e].Base == enemy)
                    continue;
                // Ayaktaki rakip kulenin menzilinden geçen kenar kapalı.
                if (Edges[e].Towers.Any(tower => Standing(tower, enemy, standing)))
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
            var kind = n.GetProperty("kind").GetString()!;
            var towerBit = kind == "tower" ? TowerBit(n.GetProperty("lane").GetString()!, n.GetProperty("tier").GetInt32()) : -1;
            nodes.Add(new MapNode(nodes.Count, n.GetProperty("id").GetString()!, n.GetProperty("x").GetDouble(), n.GetProperty("y").GetDouble(),
                kind, SideOf(n, "side"), SideOf(n, "base"), towerBit));
        }

        var index = nodes.ToDictionary(n => n.Id, n => n.Index);
        var edges = root.GetProperty("edges").EnumerateArray()
            .Select(e => new MapEdge(index[e.GetProperty("a").GetString()!], index[e.GetProperty("b").GetString()!],
                e.GetProperty("seconds").GetDouble(), SideOf(e, "base"),
                e.TryGetProperty("towers", out var towers) ? [.. towers.EnumerateArray().Select(t => index[t.GetString()!])] : []))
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
