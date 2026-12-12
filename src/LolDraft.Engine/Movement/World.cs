using LolDraft.Engine.Map;

namespace LolDraft.Engine.Movement;

/// <summary>Şampiyonun ne yaptığı (DESIGN.md §17.4).</summary>
internal enum Mode
{
    /// <summary>Boşta: evine (düzenin koridorunun ön hattı) yürür ya da orada bekler; ormancı kamp programında.</summary>
    Idle,

    /// <summary>Görevde: bir düğüme gidiyor ya da orada belli bir ana kadar kalıyor (savaş, gank, kuşatma...).</summary>
    Task,

    /// <summary>Recall: 8 sn kanal, üsse ışınlanır, kısa bekler.</summary>
    Recall,

    /// <summary>Ölü: öldüğü yerde kalır, doğunca üste belirir.</summary>
    Dead,
}

/// <summary>
/// Konumlu simülasyonun dünyası (DESIGN.md §17.4-17.7, KONUM.md §17.12): her şampiyonun her an haritada bir yeri var,
/// yürümek zaman alır. Simülasyonla aynı zaman sırasında ilerler: her işlem ve soru kendi anına kadar olan iç geçişleri
/// (görev bitti, doğdu, recall bitti, kamp temizlendi) önce işler. Alt sistemler görev verir ve sorar; dünya zar atmaz.
///
/// Boşta olan evine yürür: ev, motorun söylediği koridorun ön hattı (<c>home</c>; düzen ve kuleler değişince
/// <see cref="HomeChanged"/>). Ormancının koridoru yoksa kamp programı: kamplar 1:30'da doğar, küçük kamp 2:15, buff 5:00
/// sonra yeniden; ilk tur sabit rota (üstten ya da alttan, şampiyon adının özetinden), sonra en erken bitecek kamp;
/// yakında kamp yoksa 14. dakikadan önce nehre (yengeç), sonra mid'in kendi tarafına. Görev, ölüm ya da recall kampı
/// keser (temizlenmemiş sayılır). Recall: oyuncu başına kaydırılmış 270 sn'lik periyotla, boştaysa ve yakında savaş yoksa;
/// değilse 30 sn sonra yeniden denenir (en fazla 3 kez).
/// </summary>
internal sealed class World
{
    public const double RecallChannel = 8;
    private const double RecallStay = 6;
    private const int RecallPeriod = 270;
    private const int RecallClearance = 59;
    // Meşgulken ya da savaş yaklaşırken basılamayan recall bu kadar sn sonra yeniden denenir (en fazla RecallRetries kez).
    // Eskiden atlanıyordu: periyodik pencereler ejder ritmine denk gelince bir taraf sistematik olarak bir recall eksik
    // yapıyordu (ayna maçta mavi top 14. dk'da 6 CS önde).
    private const double RecallRetrySeconds = 30;
    private const int RecallRetries = 3;
    public const double TpChannel = 4;
    public const double TpCooldown = 240;

    private sealed class Body(string id, TeamSide side, int slot, Walker walker)
    {
        public string Id { get; } = id;
        public TeamSide Side { get; } = side;
        public int Slot { get; } = slot;
        public Walker Walker { get; } = walker;
        public Mode Mode { get; set; } = Mode.Idle;
        // Görev / ölüm / recall / kamp her değiştiğinde artar: eski geçiş artık geçersiz.
        public int Token { get; set; }
        // Boştayken gittiği yer (ev ya da kamp); null: henüz yok.
        public int? Target { get; set; }
        public double TpReadyAt { get; set; }
        // Ormancı kamp programında mı (ev değişince programı bozma).
        public bool InProgram { get; set; }
        public JungleState? Jungle { get; init; }
    }

    private sealed class JungleState(uint hash)
    {
        public string[] Route { get; } = hash % 2 == 0 ? TopStart : BotStart;
        public double Pace { get; } = 0.85 + (hash >> 3) % 31 / 100.0;
        public Dictionary<string, double> Ready { get; } = Camps.ToDictionary(k => k, _ => (double)FirstSpawn);
        public int FirstClear { get; set; }
        public int Idle { get; set; }
        public uint Hash { get; } = hash;
    }

    private const int FirstSpawn = 90;
    private const int LeaveBase = 45;
    private const int ScuttleSpawn = 210;
    private const int IdleGap = 40;
    private const int HoverMinute = 14;
    private static readonly string[] Camps = ["blue", "wolves", "raptors", "red", "gromp", "krugs"];
    private static readonly Dictionary<string, int> Clear = new() { ["blue"] = 16, ["red"] = 16, ["gromp"] = 10, ["wolves"] = 10, ["raptors"] = 10, ["krugs"] = 12 };
    private static readonly Dictionary<string, int> Respawn = new() { ["blue"] = 300, ["red"] = 300, ["gromp"] = 135, ["wolves"] = 135, ["raptors"] = 135, ["krugs"] = 135 };
    private static readonly string[] TopStart = ["blue", "gromp", "wolves", "raptors", "red", "krugs"];
    private static readonly string[] BotStart = ["red", "krugs", "raptors", "wolves", "blue", "gromp"];

    private readonly MapGraph _graph;
    private readonly Dictionary<string, Body> _bodies = [];
    private readonly Func<string, int?> _home;
    private readonly Func<double, double, bool> _fightSoon;
    private readonly PriorityQueue<Action, (double T, long Seq)> _transitions = new();
    private long _seq;
    private double _now;

    /// <param name="home">Şampiyonun evi (düzenin koridorunun ön hattı); null: ormancı kamp programında.</param>
    /// <param name="fightSoon">[başlangıç, başlangıç + süre] içinde takvimde savaş var mı (recall basılmaz).</param>
    /// <param name="standing">Takımın rakibinin o an ayaktaki kuleleri (MapGraph.TowerBit maskesi): yol kule kuralıyla.</param>
    public World(MapGraph graph, TeamDraft blue, TeamDraft red, Func<string, int?> home, Func<double, double, bool> fightSoon,
        Func<TeamSide, int> standing)
    {
        _graph = graph;
        _home = home;
        _fightSoon = fightSoon;
        foreach (var (side, team) in ((TeamSide, TeamDraft)[])[(TeamSide.Blue, blue), (TeamSide.Red, red)])
        {
            for (var slot = 0; slot < team.Champions.Count; slot++)
            {
                var id = team.Champions[slot].Id;
                var body = new Body(id, side, slot, new Walker(graph, side, Base(side), () => standing(side)))
                {
                    Jungle = slot == 1 ? new JungleState(Hash($"{id}:{(side == TeamSide.Blue ? "blue" : "red")}")) : null,
                };
                _bodies[id] = body;
                // Recall pencereleri: 60 × yuva + 360 sn'den başlayıp 270 sn'de bir. İki takım aynı takvimle (eskiden kırmızı
                // 25 sn kaydırılmıştı: ekranda aynı anda dönmesinler diye; recall artık farmı etkiliyor, taraf adaleti önce).
                for (double r = 60 * slot + 90 + RecallPeriod; r < 60 * 60; r += RecallPeriod)
                {
                    var at = r;
                    Schedule(at, () => TryRecall(body, at, RecallRetries));
                }

                Schedule(0, () => GoHome(body, 0));
            }
        }
    }

    public MapGraph Graph => _graph;

    public int Base(TeamSide side) => _graph[side == TeamSide.Blue ? "blue-base" : "red-base"].Index;

    public TeamSide SideOf(string id) => _bodies[id].Side;

    /// <summary>t anına kadar olan iç geçişleri sırasıyla işler.</summary>
    public void Advance(double t)
    {
        while (_transitions.TryPeek(out _, out var key) && key.T <= t)
        {
            var job = _transitions.Dequeue();
            _now = Math.Max(_now, key.T);
            job();
        }

        _now = Math.Max(_now, t);
    }

    // --- Sorular ---

    public Mode ModeAt(string id, double t)
    {
        Advance(t);
        return _bodies[id].Mode;
    }

    /// <summary>t anında durduğu düğüm (yürüyorsa ya da ölüyse null).</summary>
    public int? NodeAt(string id, double t)
    {
        Advance(t);
        var body = _bodies[id];
        return body.Mode == Mode.Dead ? null : body.Walker.NodeAt(t);
    }

    /// <summary>t anında yola çıksa düğüme kaç sn'de varır (ölüyse sonsuz).</summary>
    public double SecondsTo(string id, double t, int node)
    {
        Advance(t);
        var body = _bodies[id];
        return body.Mode == Mode.Dead ? double.PositiveInfinity : body.Walker.Travel(t, node);
    }

    /// <summary>
    /// t'den sonra planında vardığı düğümler ve varış anları, sırayla (ölüyse boş). Plan sonradan değişebilir (yeni görev,
    /// ölüm): soran, varış anında kişinin gerçekten orada olduğuna yeniden bakmalı.
    /// Örnek: çukura yürüyen adc → [(bot-center, 12:04), (river-bot, 12:11), (pit-dragon, 12:17)].
    /// </summary>
    public IReadOnlyList<(int Node, double T)> Upcoming(string id, double t)
    {
        Advance(t);
        var body = _bodies[id];
        if (body.Mode == Mode.Dead)
            return [];
        return [.. body.Walker.Steps.Where(s => s.T1 > t && s.From != s.To && s.F1 >= 1).Select(s => (_graph[s.To].Index, s.T1))];
    }

    /// <summary>TP hazır mı.</summary>
    public bool TpReady(string id, double t) => _bodies[id].TpReadyAt <= t;

    // --- Görevler ---

    /// <summary>
    /// Görev: t anında yola çık, düğüme yürü, en az <paramref name="holdUntil"/>'e kadar orada kal, sonra evine dön.
    /// Varış anını döndürür (ölüyse sonsuz, görev verilmez).
    /// </summary>
    public double Send(string id, double t, int node, double holdUntil)
    {
        Advance(t);
        var body = _bodies[id];
        if (body.Mode == Mode.Dead)
            return double.PositiveInfinity;
        var arrival = body.Walker.Walk(t, node);
        StartTask(body, Math.Max(holdUntil, arrival));
        return arrival;
    }

    /// <summary>
    /// TP ile görev (S1): t'de 4 sn kanal, <paramref name="ward"/>'a ışınlanır, kalan yolu yürür. Varış anını döndürür.
    /// </summary>
    public double SendByTeleport(string id, double t, int ward, int node, double holdUntil)
    {
        Advance(t);
        var body = _bodies[id];
        if (body.Mode == Mode.Dead)
            return double.PositiveInfinity;
        body.Walker.Cut(t);
        body.Walker.Teleport(t + TpChannel, ward);
        var arrival = body.Walker.Walk(t + TpChannel, node);
        body.TpReadyAt = t + TpCooldown;
        StartTask(body, Math.Max(holdUntil, arrival));
        return arrival;
    }

    /// <summary>Görevi uzat (savaş sonrası: kovala, kuleye yürü): şimdiki yerinden yeni düğüme.</summary>
    public double Extend(string id, double t, int node, double holdUntil) => Send(id, t, node, holdUntil);

    /// <summary>Görevi şimdi bitir: evine döner.</summary>
    public void Release(string id, double t)
    {
        Advance(t);
        var body = _bodies[id];
        if (body.Mode != Mode.Task)
            return;
        body.Mode = Mode.Idle;
        body.Token++;
        body.Target = null;
        GoHome(body, t);
    }

    /// <summary>Ölüm: öldüğü yerde kalır, <paramref name="until"/>'de üste doğar ve evine yürür.</summary>
    public void Die(string id, double t, double until)
    {
        Advance(t);
        var body = _bodies[id];
        body.Walker.Cut(t);
        body.InProgram = false;
        body.Mode = Mode.Dead;
        var token = ++body.Token;
        body.Target = null;
        Schedule(until, () =>
        {
            if (body.Token != token)
                return;
            body.Walker.Cut(until);
            body.Walker.Teleport(until, Base(body.Side));
            body.Mode = Mode.Idle;
            GoHome(body, until);
        });
    }

    /// <summary>Ev değişti (düzen, kule): boşta olanlar yeni evine yürür.</summary>
    public void HomeChanged(double t)
    {
        Advance(t);
        foreach (var body in _bodies.Values)
        {
            if (body.Mode != Mode.Idle)
                continue;
            var home = _home(body.Id);
            if (home is null && body.InProgram)
                continue; // ormancı programında: kampı bitirsin
            if (home != body.Target)
                GoHome(body, t);
        }
    }

    /// <summary>İzleri <paramref name="end"/>'de keser ve döndürür.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<TrackStep>> Finish(double end)
    {
        Advance(end);
        var tracks = new Dictionary<string, IReadOnlyList<TrackStep>>();
        foreach (var body in _bodies.Values)
        {
            body.Walker.Cut(end);
            tracks[body.Id] = [.. body.Walker.Steps];
        }

        return tracks;
    }

    // --- İç ---

    private void StartTask(Body body, double until)
    {
        body.InProgram = false;
        body.Mode = Mode.Task;
        var token = ++body.Token;
        body.Target = null;
        Schedule(until, () =>
        {
            if (body.Token != token || body.Mode != Mode.Task)
                return;
            body.Mode = Mode.Idle;
            GoHome(body, until);
        });
    }

    private void TryRecall(Body body, double t, int retries)
    {
        if (body.Mode != Mode.Idle || _fightSoon(t, RecallClearance))
        {
            if (retries > 0)
                Schedule(t + RecallRetrySeconds, () => TryRecall(body, t + RecallRetrySeconds, retries - 1));
            return;
        }

        body.Walker.Cut(t);
        body.Walker.Teleport(t + RecallChannel, Base(body.Side));
        body.InProgram = false;
        body.Mode = Mode.Recall;
        var token = ++body.Token;
        body.Target = null;
        Schedule(t + RecallChannel + RecallStay, () =>
        {
            if (body.Token != token)
                return;
            body.Mode = Mode.Idle;
            GoHome(body, t + RecallChannel + RecallStay);
        });
    }

    private void GoHome(Body body, double t)
    {
        if (body.Mode != Mode.Idle)
            return;
        var home = _home(body.Id);
        if (home is null && body.Jungle is { } jungle)
        {
            body.InProgram = true;
            JungleStep(body, jungle, t);
            return;
        }

        body.InProgram = false;

        var node = home ?? Base(body.Side);
        body.Target = node;
        if (body.Walker.NodeAt(t) != node)
            body.Walker.Walk(t, node);
    }

    // Ormancının bir sonraki ziyareti: kamp (temizlenince sıradaki) ya da dolaşma (süre bitince sıradaki).
    private void JungleStep(Body body, JungleState j, double t)
    {
        var token = ++body.Token;
        if (t < LeaveBase)
        {
            body.Target = Base(body.Side);
            Schedule(LeaveBase, () => { if (body.Token == token && body.Mode == Mode.Idle) JungleStep(body, j, LeaveBase); });
            return;
        }

        string camp;
        var node = Camps.ToDictionary(k => k, k => _graph[$"{(body.Side == TeamSide.Blue ? "blue" : "red")}-{k}"].Index);
        if (j.FirstClear < j.Route.Length)
        {
            camp = j.Route[j.FirstClear];
        }
        else
        {
            double Finish(string k) => Math.Max(t + body.Walker.Travel(t, node[k]), j.Ready[k]) + Clear[k] * j.Pace;
            camp = Camps.OrderBy(Finish).ThenBy(k => Array.IndexOf(j.Route, k)).First();
        }

        var travel = body.Walker.Travel(t, node[camp]);
        var finish = Math.Max(t + travel, j.Ready[camp]) + Clear[camp] * j.Pace;
        if (j.FirstClear >= j.Route.Length && finish - t > IdleGap && t >= ScuttleSpawn)
        {
            // Dolaşma: kamp doğmadan yola çıkacağı ana kadar (en az 5, en çok 25 sn).
            var hover = t / 60 >= HoverMinute
                ? _graph[$"{(body.Side == TeamSide.Blue ? "blue" : "red")}-mid-f1"].Index
                : _graph[(j.Hash + (uint)j.Idle) % 2 == 0 ? "river-top" : "river-bot"].Index;
            j.Idle++;
            var end = Math.Min(Math.Max(j.Ready[camp] - travel, t + 5), t + 25);
            body.Target = hover;
            body.Walker.Walk(t, hover);
            Schedule(end, () => { if (body.Token == token && body.Mode == Mode.Idle) JungleStep(body, j, end); });
            return;
        }

        body.Target = node[camp];
        body.Walker.Walk(t, node[camp]);
        Schedule(finish, () =>
        {
            if (body.Token != token || body.Mode != Mode.Idle)
                return;
            j.Ready[camp] = finish + Respawn[camp];
            if (j.FirstClear < j.Route.Length)
                j.FirstClear++;
            JungleStep(body, j, finish);
        });
    }

    private void Schedule(double t, Action job) => _transitions.Enqueue(job, (Math.Max(t, _now), _seq++));

    // FNV-1a: ormancının başlangıç tarafı ve hızı (zar değil, motorun zar akışlarına dokunmaz).
    private static uint Hash(string s)
    {
        var h = 2166136261u;
        foreach (var ch in s)
            h = unchecked((h ^ ch) * 16777619u);
        return h;
    }
}
