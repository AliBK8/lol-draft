using LolDraft.Engine.Events;
using LolDraft.Engine.Map;

namespace LolDraft.Engine.Movement;

/// <summary>
/// Konumlu simülasyonun 2. adımı (DESIGN.md §17.9): maçın olaylarından her şampiyonun izi. Kurallar ekrandan
/// (web positions.ts, engagement.ts, jungle.ts; §5.1, §8.26, §8.34, §8.47-8.50) motora taşındı; hedefler artık
/// grafiğin düğümleri, yollar takım kuralıyla grafikten.
///
/// Bu adımda iz sadece kayıttır: hiçbir zara, karara, olaya girmez (parmak izi aynı). Olaylar konumdan doğmaz;
/// olaylara göre yürünür, ekranın eskiden tahmin ettiği gibi. 3. adımda alt sistemler konuma bakacak (yetişemeyen
/// savaşa girmez, kule yanında kimse yokken düşmez) ve bu sınıfın olaydan hedef çıkaran kısmı küçülecek.
///
/// Öncelik (her oyun saniyesi): ölü → olay (objektif, kuşatma, gank, nehir, istila, yakalanma, split) → recall →
/// ormancının programı (düzende koridoru yoksa) → düzenin koridorunun ön hattı.
/// </summary>
internal sealed class Choreography
{
    // Olay pencereleri (engagement.ts ile aynı).
    private const int ObjectiveBefore = 22;
    private const int ObjectiveAfter = 5;
    private const int FlankLate = 9;
    private const int SplitBefore = 20;
    private const int SplitAfter = 4;
    private const int Lookahead = 25;

    // Recall: oyuncu başına kaydırılmış periyotla 14 sn'lik pencere; yaklaşan savaştan önce basılmaz.
    private const int RecallPeriod = 270;
    private const int RecallWindow = 14;
    private const int RecallClearance = 45;

    // Ormancı bu dakikadan sonra boşta mid'in kendi tarafında dolaşır (öncesinde nehirde, yengeç).
    private const int HoverMinute = 14;

    private readonly MapGraph _graph;
    private readonly IReadOnlyList<MatchEvent> _events;
    private readonly Dictionary<string, (TeamSide Side, int Slot)> _roster = [];
    // Her saniyenin kule durumu: [kaybeden taraf, koridor] kaç kule düştü.
    private readonly int[][,] _lostAt;
    private readonly int _end;

    private Choreography(MapGraph graph, TeamDraft blue, TeamDraft red, IReadOnlyList<MatchEvent> events, double end)
    {
        _graph = graph;
        _events = events;
        _end = (int)Math.Ceiling(end);
        foreach (var (side, team) in ((TeamSide, TeamDraft)[])[(TeamSide.Blue, blue), (TeamSide.Red, red)])
        {
            for (var slot = 0; slot < team.Champions.Count; slot++)
                _roster[team.Champions[slot].Id] = (side, slot);
        }

        _lostAt = new int[_end + 1][,];
        var lost = new int[2, 3];
        var k = 0;
        var towers = events.OfType<TowerEvent>().OrderBy(e => e.T).ToList();
        for (var t = 0; t <= _end; t++)
        {
            for (; k < towers.Count && towers[k].T <= t; k++)
            {
                var e = towers[k];
                var loser = (int)e.Side.Opponent();
                lost[loser, (int)e.Lane] = Math.Max(lost[loser, (int)e.Lane], e.Tier + 1);
            }

            _lostAt[t] = (int[,])lost.Clone();
        }
    }

    /// <summary>Maçın izleri: şampiyon → adımlar. <paramref name="end"/>: izin bittiği oyun saniyesi.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<TrackStep>> Tracks(
        TeamDraft blue, TeamDraft red, IReadOnlyList<MatchEvent> events, double end)
    {
        var graph = MapGraph.Default;
        var c = new Choreography(graph, blue, red, events, end);
        var tracks = new Dictionary<string, IReadOnlyList<TrackStep>>();
        foreach (var (id, (side, slot)) in c._roster)
        {
            var targets = new Target[c._end + 1];
            var jungle = slot == 1 ? new JungleProgram(c, id, side, slot) : null;
            for (var t = 0; t <= c._end; t++)
                targets[t] = c.TargetAt(id, side, slot, t, jungle);
            tracks[id] = new TrackBuilder(graph, side).Build(targets, c.Base(side));
        }

        return tracks;
    }

    private int Node(string id) => _graph[id].Index;
    private int Base(TeamSide side) => Node($"{Name(side)}-base");
    private static string Name(TeamSide side) => side == TeamSide.Blue ? "blue" : "red";
    private static string Name(Lane lane) => lane switch { Lane.Top => "top", Lane.Mid => "mid", _ => "bot" };

    private static string Name(JungleCamp camp) => camp switch
    {
        JungleCamp.Raptors => "raptors",
        JungleCamp.Wolves => "wolves",
        JungleCamp.Krugs => "krugs",
        _ => throw new ArgumentOutOfRangeException(nameof(camp)),
    };

    private int Pit(Objective objective) => objective switch
    {
        Objective.Dragon or Objective.Elder => Node("pit-dragon"),
        Objective.Herald or Objective.Baron => Node("pit-baron"),
        _ => Node("mid-center"),
    };

    private int River(RiverSide river) => Node(river == RiverSide.Top ? "river-top" : "river-bot");

    /// <summary>
    /// Koridorun ön hattı (positions.ts laneFront, §8.60): bir taraf daha çok kule kaybettiyse onun yıkılan son
    /// kulesiyle ayakta kalan sıradaki kulesi arası (kule arası düğümü; üç kule de düştüyse üssü), eşitse koridor ortası.
    /// Örnek: kırmızı top dış kulesi düştü → red-top-f1.
    /// </summary>
    private int Front(Lane lane, int t)
    {
        var lost = _lostAt[Math.Clamp(t, 0, _end)];
        var (b, r) = (lost[(int)TeamSide.Blue, (int)lane], lost[(int)TeamSide.Red, (int)lane]);
        if (b == r)
            return Node($"{Name(lane)}-center");
        var (side, k) = r > b ? (TeamSide.Red, r) : (TeamSide.Blue, b);
        return k >= 3 ? Base(side) : Node($"{Name(side)}-{Name(lane)}-f{k}");
    }

    private Target TargetAt(string id, TeamSide side, int slot, int t, JungleProgram? jungle)
    {
        if (DeadAt(id, t))
            return new Target(StationKind.Dead, Base(side));

        switch (Engagement(id, side, slot, t))
        {
            case { Recall: true }:
                return new Target(StationKind.Recall, Base(side));
            case { Node: var node, Deadline: var deadline }:
                return new Target(StationKind.Event, node, deadline);
        }

        var posts = PostsAt(side, t);
        if (slot == 1 && posts?[slot] is null)
            return new Target(StationKind.Idle, jungle!.At(t));

        var lane = posts?[slot] ?? HomeLane(slot);
        return new Target(StationKind.Idle, Front(lane, t));
    }

    /// <summary>Düzen bilinmiyorsa (14. dk'dan önce) rolün koridoru: herkes kendi koridorunda.</summary>
    private static Lane HomeLane(int slot) => slot switch
    {
        0 => Lane.Top,
        2 => Lane.Mid,
        _ => Lane.Bot,
    };

    private IReadOnlyList<Lane?>? PostsAt(TeamSide side, int t)
    {
        IReadOnlyList<Lane?>? posts = null;
        foreach (var e in _events)
        {
            if (e.T > t)
                break;
            if (e is LayoutEvent layout && layout.Side == side)
                posts = layout.Posts;
        }

        return posts;
    }

    private bool DeadAt(string id, double t)
    {
        var dead = false;
        foreach (var e in _events)
        {
            if (e.T > t)
                break;
            if (e is KillEvent k && k.VictimId == id)
                dead = k.Until > t;
        }

        return dead;
    }

    private readonly record struct Busy(int Node, double? Deadline, bool Recall);

    /// <summary>Şampiyon t anında bir olayla meşgul mü (engagement.ts ile aynı pencereler); recall da burada.</summary>
    private Busy? Engagement(string id, TeamSide side, int slot, int t)
    {
        foreach (var e in _events)
        {
            if (e.T > t + Lookahead)
                break;
            switch (e)
            {
                case FlankEvent f when f.FlankerIds.Contains(id) && t >= f.T - ObjectiveBefore && t <= f.T + ObjectiveAfter:
                    // Arkadan kapatma: savaştan 9 sn öncesine kadar koridorunda, sonra çukura.
                    if (t < f.T - FlankLate)
                        return null;
                    return new Busy(Pit(f.Objective), f.T, false);
                case ObjectiveEvent o:
                    if (!o.Contested && o.Side != side)
                        break;
                    if (t >= o.T - ObjectiveBefore && t <= o.T + ObjectiveAfter)
                        return new Busy(Pit(o.Objective), o.T, false);
                    break;
                case SiegeEvent s when t >= s.T - s.Lead && t <= s.T + s.Tail:
                {
                    var defender = s.Side.Opponent();
                    var node = s.Lane is { } lane ? Node($"{Name(defender)}-{Name(lane)}-2") : Base(defender);
                    return new Busy(node, s.T, false);
                }

                case MoveEvent m when m.ParticipantIds.Contains(id) && t >= m.T - m.Lead && t <= m.T + m.Tail:
                    if (m.River is { } river)
                        return new Busy(River(river), m.T, false);
                    if (m.Lane is { } moveLane)
                        return new Busy(Front(moveLane, t), m.T, false);
                    break;
                case InvadeEvent i when (i.InvaderIds.Contains(id) || i.DefenderIds.Contains(id)) && t >= i.T - i.Lead && t <= i.T + i.Tail:
                    return new Busy(Node($"{Name(i.Side.Opponent())}-{Name(i.Camp)}"), i.T, false);
                case CatchEvent c when (c.HunterIds.Contains(id) || c.HelperIds.Contains(id) || c.VictimId == id)
                    && t >= c.T - c.Lead && t <= c.T + c.Tail:
                    if (c.Jungle is { } jungleSide && c.Camp is { } camp)
                        return new Busy(Node($"{Name(jungleSide)}-{Name(camp)}"), c.T, false);
                    if (c.Lane is { } catchLane)
                        return new Busy(Front(catchLane, t), c.T, false);
                    break;
                case SplitEvent s when (s.SplitterId == id || s.AnswererId == id) && t >= s.T - SplitBefore && t <= s.T + SplitAfter:
                {
                    // Split: savunanın o koridordaki sıradaki ayakta kulesi.
                    var defender = s.Side.Opponent();
                    var tier = Math.Min(2, _lostAt[Math.Clamp(t, 0, _end)][(int)defender, (int)s.Lane]);
                    return new Busy(Node($"{Name(defender)}-{Name(s.Lane)}-{tier}"), s.T, false);
                }
            }
        }

        var offset = 60 * slot + (side == TeamSide.Red ? 25 : 0) + 90 + RecallPeriod;
        var windowStart = t - (t - offset) % RecallPeriod;
        if (t > offset && t - windowStart < RecallWindow && !FightSoon(windowStart, RecallWindow + RecallClearance))
            return new Busy(Base(side), null, true);
        return null;
    }

    private bool FightSoon(double from, double span)
    {
        foreach (var e in _events)
        {
            if (e.T > from + span)
                return false;
            if (e.T >= from && e is ObjectiveEvent or SiegeEvent)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Ormancının programı (jungle.ts): kamptan kampa. Kamplar 1:30'da doğar; küçük kamp 2:15, buff 5:00 sonra yeniden.
    /// İlk tur sabit rota (üstten ya da alttan), sonra en erken bitirebileceği kamp. Meşgulken kamp temizlenmez.
    /// Yakında kamp yoksa 14. dakikadan önce nehre (yengeç), sonra mid'in kendi tarafına. Başlangıç tarafı ve temizleme
    /// hızı şampiyon adından (zar değil: motorun zar akışlarına dokunmaz).
    /// </summary>
    private sealed class JungleProgram
    {
        private const int FirstSpawn = 90;
        private const int LeaveBase = 45;
        private const int ScuttleSpawn = 210;
        private const int IdleGap = 40;

        private static readonly string[] Camps = ["blue", "wolves", "raptors", "red", "gromp", "krugs"];
        private static readonly Dictionary<string, int> Clear = new() { ["blue"] = 16, ["red"] = 16, ["gromp"] = 10, ["wolves"] = 10, ["raptors"] = 10, ["krugs"] = 12 };
        private static readonly Dictionary<string, int> Respawn = new() { ["blue"] = 300, ["red"] = 300, ["gromp"] = 135, ["wolves"] = 135, ["raptors"] = 135, ["krugs"] = 135 };
        private static readonly string[] TopStart = ["blue", "gromp", "wolves", "raptors", "red", "krugs"];
        private static readonly string[] BotStart = ["red", "krugs", "raptors", "wolves", "blue", "gromp"];

        private readonly List<(double Start, int Node)> _visits = [];
        private readonly int _base;

        public JungleProgram(Choreography c, string id, TeamSide side, int slot)
        {
            _base = c.Base(side);
            var h = Hash($"{id}:{Name(side)}");
            var route = h % 2 == 0 ? TopStart : BotStart;
            var pace = 0.85 + (h >> 3) % 31 / 100.0;
            var ready = Camps.ToDictionary(k => k, _ => (double)FirstSpawn);
            var node = Camps.ToDictionary(k => k, k => c.Node($"{Name(side)}-{k}"));
            bool Busy(int t) => c.DeadAt(id, t) || c.Engagement(id, side, slot, t) is not null;
            double Travel(int? from, int to) => from is { } f ? c._graph.Seconds(side, f, to) : 12;

            double t = LeaveBase;
            int? pos = _base;
            var firstClear = 0;
            var idle = 0;
            while (t < c._end)
            {
                if (Busy((int)t))
                {
                    t += 1;
                    pos = null;
                    continue;
                }

                string camp;
                if (firstClear < route.Length)
                {
                    camp = route[firstClear];
                }
                else
                {
                    var now = t;
                    var from = pos;
                    double Finish(string k) => Math.Max(now + Travel(from, node[k]), ready[k]) + Clear[k] * pace;
                    camp = Camps.OrderBy(Finish).ThenBy(k => Array.IndexOf(route, k)).First();
                }

                var arrive = t + Travel(pos, node[camp]);
                var finish = Math.Max(arrive, ready[camp]) + Clear[camp] * pace;
                var target = node[camp];
                var end = finish;
                var isCamp = true;
                if (firstClear >= route.Length && finish - t > IdleGap && t >= ScuttleSpawn)
                {
                    // Dolaşma: kamp doğmadan yola çıkacağı ana kadar (en az 5, en çok 25 sn).
                    target = t / 60 >= HoverMinute
                        ? c.Node($"{Name(side)}-mid-f1")
                        : c.Node((h + idle) % 2 == 0 ? "river-top" : "river-bot");
                    idle++;
                    isCamp = false;
                    end = Math.Min(Math.Max(ready[camp] - Travel(null, node[camp]), t + 5), t + 25);
                }

                // Ziyaret meşguliyetle kesilebilir: kesilen kamp temizlenmemiş sayılır.
                var interrupted = false;
                for (var x = (int)Math.Ceiling(t) + 1; x < end; x++)
                {
                    if (Busy(x))
                    {
                        end = x;
                        interrupted = true;
                        break;
                    }
                }

                _visits.Add((t, target));
                if (isCamp && !interrupted)
                {
                    ready[camp] = finish + Respawn[camp];
                    pos = target;
                    if (firstClear < route.Length)
                        firstClear++;
                }
                else if (!isCamp)
                {
                    pos = null;
                }

                t = end;
            }
        }

        /// <summary>t anındaki ziyaretin düğümü; programdan önce üs.</summary>
        public int At(int t)
        {
            if (_visits.Count == 0 || t < _visits[0].Start)
                return _base;
            int lo = 0, hi = _visits.Count - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) >> 1;
                if (_visits[mid].Start <= t)
                    lo = mid;
                else
                    hi = mid - 1;
            }

            return _visits[lo].Node;
        }

        // FNV-1a (jungle.ts hash ile aynı).
        private static uint Hash(string s)
        {
            var h = 2166136261u;
            foreach (var ch in s)
                h = unchecked((h ^ ch) * 16777619u);
            return h;
        }
    }
}
