using LolDraft.Engine.Map;

namespace LolDraft.Engine.Movement;

/// <summary>Saniyenin hedefi: ne yapıyor, hangi düğüme, olaysa en geç varış anı.</summary>
internal enum StationKind
{
    /// <summary>Boşta: düzenin yeri, koridorun ön hattı, orman turu.</summary>
    Idle,

    /// <summary>Olay (savaş, gank, kuşatma...): oraya zamanında varmak için erken yola çıkar.</summary>
    Event,

    /// <summary>Recall: yerinde 8 sn kanal, sonra üsse ışınlanır.</summary>
    Recall,

    /// <summary>Ölü: öldüğü yerde kalır, doğunca üste belirir.</summary>
    Dead,
}

/// <param name="Deadline">Olayda en geç varış anı (olayın saniyesi); yetişemeyen hızlanır.</param>
internal readonly record struct Target(StationKind Kind, int Node, double? Deadline = null);

/// <summary>
/// Saniye saniye hedeflerden şampiyonun izi (DESIGN.md §17.4). Ekranın eski kuralı (web movement.ts, §8.26) motora
/// taşındı; fark: yol grafikten (takım kuralıyla, rakip üsten geçmez) ve süre kenarın süresi.
/// 1. Aynı hedefin ardışık saniyeleri bir durak olur.
/// 2. Duraklar sırayla yürünür. Olay durağına başlangıcında varmak için yol süresi kadar erken çıkılır; yetişemeyen
///    en fazla <see cref="MaxBoost"/> kat hızlanır (konumlu simülasyonun 3. adımında kalkacak: yetişemeyen savaşa girmez).
/// 3. Yeni bir durak eskisini keser: yürüyüş o anda olduğu yerde biter, yeni yol oradan başlar (kenarın ortasındaysa
///    ileri ya da geri, hangisi kısaysa).
/// </summary>
internal sealed class TrackBuilder(MapGraph graph, TeamSide side)
{
    /// <summary>Recall kanalı (sn).</summary>
    public const double RecallChannel = 8;

    /// <summary>Olaya yetişemeyen bu kata kadar hızlanır.</summary>
    public const double MaxBoost = 2;

    private readonly List<TrackStep> _steps = [];

    /// <summary>Kenar üstünde bir yer: <see cref="From"/>'dan <see cref="To"/>'ya oranı <see cref="F"/>. Düğümde: From = To.</summary>
    private readonly record struct Place(int From, int To, double F)
    {
        public bool AtNode => From == To || F <= 0 || F >= 1;
        public int Node => F >= 1 ? To : From;
    }

    /// <param name="targets">Saniye başına hedef (indeks = oyun saniyesi).</param>
    /// <param name="spawn">Başlangıç düğümü (üs).</param>
    public IReadOnlyList<TrackStep> Build(IReadOnlyList<Target> targets, int spawn)
    {
        _steps.Clear();
        Teleport(0, spawn);
        var floor = 0.0;

        foreach (var (start, end, target) in Stations(targets))
        {
            switch (target.Kind)
            {
                case StationKind.Dead:
                    // Öldüğü yerde kalır (ekran silik çizer); doğunca üste belirir.
                    Cut(start);
                    Teleport(end, spawn);
                    floor = end;
                    continue;
                case StationKind.Recall:
                {
                    var t = Math.Max(start, floor);
                    Cut(t);
                    Teleport(t + RecallChannel, spawn);
                    floor = t + RecallChannel;
                    continue;
                }
            }

            var hard = target.Kind == StationKind.Event;
            var depart = start;
            if (hard)
                depart -= Travel(EndPlace(), target.Node);
            depart = Math.Max(depart, floor);
            Cut(depart);
            var from = EndPlace();
            var travel = Travel(from, target.Node);
            if (travel > 0.01)
            {
                var speed = 1.0;
                // Yetişemiyorsa hızlan (en fazla MaxBoost kat): olay anında olay yerinde olsun.
                if (hard && target.Deadline is { } deadline && depart + travel > deadline)
                    speed = travel / Math.Max(travel / MaxBoost, deadline - depart);
                Walk(depart, from, target.Node, speed);
            }

            if (hard)
                floor = Math.Max(floor, Math.Max(end, _steps[^1].T1));
        }

        return [.. _steps];
    }

    /// <summary>Aynı hedefin ardışık saniyeleri bir durak: [başlangıç, bitiş).</summary>
    private static IEnumerable<(double Start, double End, Target Target)> Stations(IReadOnlyList<Target> targets)
    {
        var i = 0;
        while (i < targets.Count)
        {
            var j = i + 1;
            while (j < targets.Count && targets[j] == targets[i])
                j++;
            yield return (i, j, targets[i]);
            i = j;
        }
    }

    private void Teleport(double t, int node) =>
        _steps.Add(new TrackStep(t, t, graph.Nodes[node].Id, graph.Nodes[node].Id, 0, 0));

    private Place EndPlace() => PlaceOf(_steps[^1], _steps[^1].F1);

    private Place PlaceOf(TrackStep step, double f) => new(graph[step.From].Index, graph[step.To].Index, f);

    /// <summary>t'den sonraki planları at, t anında yürüyen adımı orada kes.</summary>
    private void Cut(double t)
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

    /// <summary>Yerden düğüme süre: kenarın ortasındaysa ileri ya da geri, hangisi kısaysa.</summary>
    private double Travel(Place place, int to) => Options(place).Min(o => o.Seconds + graph.Seconds(side, o.Node, to));

    // Kenar ortasındaki yerden düğüme çıkış seçenekleri: (varılan düğüm, o düğüme kadar süre, ilk adım).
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

    private void Walk(double depart, Place from, int to, double speed)
    {
        var best = Options(from).MinBy(o => o.Seconds + graph.Seconds(side, o.Node, to));
        var t = depart;
        if (best.First is { } first)
        {
            var d = (1 - first.F0) * EdgeSeconds(first.From, first.To) / speed;
            _steps.Add(new TrackStep(t, t + d, graph.Nodes[first.From].Id, graph.Nodes[first.To].Id, first.F0, 1));
            t += d;
        }

        var route = graph.Route(side, best.Node, to);
        for (var k = 1; k < route.Count; k++)
        {
            var d = EdgeSeconds(route[k - 1], route[k]) / speed;
            _steps.Add(new TrackStep(t, t + d, graph.Nodes[route[k - 1]].Id, graph.Nodes[route[k]].Id, 0, 1));
            t += d;
        }
    }

    private double EdgeSeconds(int a, int b) => graph.Edges[graph.EdgeBetween(a, b)].Seconds;
}
