using LolDraft.Engine.Events;
using LolDraft.Engine.Map;
using LolDraft.Engine.Movement;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Konumlu simülasyon (DESIGN.md §17, KONUM.md §17.12): motorun dünyası. Her şampiyonun haritada yeri var, yürümek zaman
/// alır; savaşa sadece yetişen girer.
///
/// Savaş çağrısı: objektiften 35 sn önce (takvimden; takvime geç yazılan Baron gibi objektiflerde dakika başında) iki
/// takımın yaşayanları çukura çağrılır. Ejderde takasa giden takım ve splitçi çağrılmaz. Savaşa 25 sn'den geç varacak
/// olan hiç yola çıkmaz, koridorunda kalır (S4). Top laner TP'siyle gelebilir (S1): 4 sn kanal, çukurun nehrine ışınlanır.
/// Savaş anında: 25 sn içinde varacak olan savaşta (ihtimalde sayılır), ama kill'lere ancak vardığı andan sonra girer
/// (geç gelen ilk kill'leri kaçırır). Kalanlar savaşta yok: savaş 4'e 5, 3'e 5.
/// Örnek: ejder 12:30, çağrı 11:55. Ormancı 12 sn, mid 16, bot ikilisi 15 sn uzakta: hepsi savaşta. Top 36 sn uzakta:
/// 11:55 + 36 = 12:31, 25 sn sınırının içinde, geç girer; TP'si hazırsa 11:59'da nehirde, 12:07'de çukurda.
/// </summary>
internal sealed partial class MatchRun
{
    /// <summary>Savaş çağrısı savaştan kaç sn önce (S3).</summary>
    private const double CallLeadSeconds = 35;

    /// <summary>Savaşa en geç bu kadar sn sonra varan hâlâ savaşta (geç girer).</summary>
    private const double LateJoinSeconds = 25;

    /// <summary>TP'yi kullanmaya değer: yürüyerek bundan geç varacaksa.</summary>
    private const double TpWorthSeconds = 10;

    /// <summary>Savaştan sonra savaş yerinde kalma (sn), sonra evine döner.</summary>
    private const double FightTailSeconds = 5;

    private World _world = null!;

    // Savaşın çağrısı: kim, ne zaman varır. Anahtar savaşın saniyesi.
    private readonly Dictionary<double, Dictionary<string, double>> _musters = [];
    private readonly HashSet<double> _mustered = [];

    // Çağrıda planlanan split (savaş anında oynanır). Anahtar savaşın saniyesi.
    private readonly Dictionary<double, Split?> _plannedSplits = [];

    // Dakikayı aşan işler (yürüyüşün sonu): bir sonraki dakikanın başında zaman çizelgesine geri yazılır.
    private readonly List<(double T, Action Job)> _carried = [];

    private void CreateWorld() =>
        _world = new World(MapGraph.Default, _blue, _red, HomeNode, FightSoon, StandingEnemyTowers);

    /// <summary>
    /// Takımın rakibinin ayaktaki kuleleri (MapGraph kule kuralı): yürüyüşler bunların dibinden ve menzilinden geçmez.
    /// Örnek: mavi, kırmızının mid dış kulesini yıktı → maskede mid'in 0. biti kapalı, mavi kurtlara kule arasından gidebilir.
    /// </summary>
    private int StandingEnemyTowers(TeamSide side)
    {
        var mask = 0;
        foreach (var lane in Lanes)
        {
            // _towersDestroyed[side, lane]: side'ın o koridorda yıktığı kule sayısı; sıradakiler ayakta.
            for (var tier = _towersDestroyed[(int)side, (int)lane]; tier < TowersPerLane; tier++)
                mask |= 1 << MapGraph.TowerBit(Name(lane), tier);
        }

        return mask;
    }

    private ChampionProfile Profile(string id) => Team(_sideOf[id]).Champions[_slotOf[id]];

    // Evi: düzenin koridorunun ön hattı; ormancının koridoru yoksa kamp programı (null).
    private int? HomeNode(string id) => Post(Profile(id)) is { } lane ? FrontNode(lane) : null;

    private static string Name(TeamSide side) => side == TeamSide.Blue ? "blue" : "red";
    private static string Name(Lane lane) => lane switch { Lane.Top => "top", Lane.Mid => "mid", _ => "bot" };
    private static int Node(string id) => MapGraph.Default[id].Index;

    private static int PitNode(Objective objective) => objective switch
    {
        Objective.Dragon or Objective.Elder => Node("pit-dragon"),
        Objective.Herald or Objective.Baron => Node("pit-baron"),
        _ => Node("mid-center"),
    };

    // TP'nin ışınlandığı yer: çukurun nehri (ward).
    private static int WardNode(Objective objective) => objective switch
    {
        Objective.Dragon or Objective.Elder => Node("river-bot"),
        Objective.Herald or Objective.Baron => Node("river-top"),
        _ => Node("mid-center"),
    };

    /// <summary>
    /// Koridorun ön hattı (§8.60): kule kaybı eşitse koridor ortası, değilse daha çok kaybedenin yıkılan son kulesiyle
    /// sıradaki arası (kule arası düğümü). Üçü de düştüyse inhibitör kulesinin yeri: üssün kapısı (üssün içi ev olmaz,
    /// rakip oraya ancak kuşatmada girer). Örnek: kırmızı top dış kulesi düştü → red-top-f1.
    /// </summary>
    private int FrontNode(Lane lane)
    {
        // _towersDestroyed[taraf]: o tarafın yıktığı (rakibin kaybettiği) kuleler.
        var blueLost = _towersDestroyed[(int)TeamSide.Red, (int)lane];
        var redLost = _towersDestroyed[(int)TeamSide.Blue, (int)lane];
        if (blueLost == redLost)
            return Node($"{Name(lane)}-center");
        var (side, k) = redLost > blueLost ? (TeamSide.Red, redLost) : (TeamSide.Blue, blueLost);
        return Node(k >= TowersPerLane ? $"{Name(side)}-{Name(lane)}-2" : $"{Name(side)}-{Name(lane)}-f{k}");
    }

    // Recall basılmasın: [from, from + span] içinde takvimde savaş (objektif) var mı.
    private bool FightSoon(double from, double span)
    {
        foreach (var minute in _objectiveAt.Keys)
        {
            var fightT = (minute - 1) * 60 + ObjectiveSecond;
            if (fightT >= from && fightT <= from + span)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Buluşma (§17.12): verilenler (yaşayanlar) düğüme yürür, son varış anını döndürür; orada en az o ana + kalma süresi
    /// kadar kalırlar. Olay son varan gelince çözülür (yakalanma, istila).
    /// </summary>
    private double Gather(IEnumerable<ChampionProfile> champions, double t, int node, double stay = FightTailSeconds)
    {
        var alive = champions.Where(c => _deaths.IsAlive(c, t)).Distinct().ToList();
        var meet = alive.Select(c => t + _world.SecondsTo(c.Id, t, node)).DefaultIfEmpty(t).Max();
        foreach (var c in alive)
            _world.Send(c.Id, t, node, meet + stay);
        return meet;
    }

    private int CampNode(TeamSide owner, JungleCamp camp) => Node($"{Name(owner)}-{camp switch
    {
        JungleCamp.Raptors => "raptors",
        JungleCamp.Wolves => "wolves",
        _ => "krugs",
    }}");

    // Döngünün işlediği dakika (MatchRun.cs).
    private int _loopMinute;

    /// <summary>
    /// İş, döngünün işlediği dakikayı aşıyorsa bir sonraki dakikaya taşınır: zaman çizelgesi dakika sonunda temizlenir,
    /// ve dakikanın sonrasındaki iş, sonraki dakikanın başında verilen görevlerden (çağrı) önce çalışmamalı.
    /// </summary>
    private void AtAnyTime(double t, Action job)
    {
        if (t < _loopMinute * 60)
            At(t, job);
        else
            _carried.Add((t, job));
    }

    private void RestoreCarried()
    {
        foreach (var (t, job) in _carried)
            At(t, job);
        _carried.Clear();
    }

    // Dakika başında: çağrı zamanı bu dakikaya düşen objektiflerin çağrısı (bu ve sonraki dakikanın objektifleri).
    private void ScheduleCalls(int minute)
    {
        var start = (minute - 1) * 60;
        foreach (var m in (int[])[minute, minute + 1])
        {
            if (!_objectiveAt.TryGetValue(m, out var objective))
                continue;
            var fightT = (m - 1) * 60 + ObjectiveSecond;
            if (_mustered.Contains(fightT))
                continue;
            var callT = Math.Max(start, fightT - CallLeadSeconds);
            if (callT >= minute * 60)
                continue;
            _mustered.Add(fightT);
            At(callT, () => MusterObjective(m, objective, fightT, callT));
        }
    }

    // Objektif çağrısı: takasa giden takım ve splitçi hariç iki takımın yaşayanları.
    private void MusterObjective(int minute, Objective objective, double fightT, double callT)
    {
        var sides = new List<TeamSide>();
        foreach (var side in (TeamSide[])[TeamSide.Blue, TeamSide.Red])
        {
            var traded = _calls.TryGetValue(minute, out var call)
                         && (side == TeamSide.Blue ? call.Blue : call.Red) == DecisionOption.Trade;
            if (!traded)
                sides.Add(side);
        }

        // Split (K12) çağrıda planlanır: splitçi çukura gitmez, koridorunda iter.
        var split = objective != Objective.FinalFight ? PlanSplit(minute, objective, callT) : null;
        _plannedSplits[fightT] = split;
        if (split is not null)
        {
            // Splitçi (ve cevap veren) savunanın o koridordaki sıradaki kulesine yürür.
            var tier = Math.Min(TowersPerLane - 1, _towersDestroyed[(int)split.Side, (int)split.Lane]);
            var tower = Node($"{Name(split.Side.Opponent())}-{Name(split.Lane)}-{tier}");
            Gather(split.Absent, callT, tower, stay: fightT - callT + SplitTowerDelay);
        }
        var champions = sides.SelectMany(s => Team(s).Champions).Except(split?.Absent ?? []).ToList();
        Muster(fightT, callT, PitNode(objective), WardNode(objective), champions);
    }

    /// <summary>
    /// Çağrı: <paramref name="callT"/>'de yaşayan çağrılanlar savaş yerine yürür (top laner gerekirse TP'yle). Savaşa
    /// 25 sn'den geç varacak olan yola çıkmaz. Varış anları savaşın kaydına yazılır.
    /// </summary>
    private void Muster(double fightT, double callT, int node, int ward, IEnumerable<ChampionProfile> champions)
    {
        var arrivals = new Dictionary<string, double>();
        foreach (var c in champions)
        {
            if (!_deaths.IsAlive(c, callT))
                continue;
            var arrival = callT + _world.SecondsTo(c.Id, callT, node);
            var useTp = false;
            if (_slotOf[c.Id] == 0 && arrival > fightT + TpWorthSeconds && _world.TpReady(c.Id, callT))
            {
                var byTp = callT + World.TpChannel + MapGraph.Default.Seconds(_sideOf[c.Id], ward, node, StandingEnemyTowers(_sideOf[c.Id]));
                useTp = byTp < arrival;
                if (useTp)
                    arrival = byTp;
            }

            if (arrival > fightT + LateJoinSeconds)
                continue;
            arrivals[c.Id] = useTp
                ? _world.SendByTeleport(c.Id, callT, ward, node, fightT + FightTailSeconds)
                : _world.Send(c.Id, callT, node, fightT + FightTailSeconds);
        }

        _musters[fightT] = arrivals;
    }

    /// <summary>
    /// Savaşta olmayanlar: çağrılmayan, ölü ya da 25 sn'den geç varacak olanlar. Çağrı yoksa (eski kural, test) kimse.
    /// </summary>
    private List<ChampionProfile> NotInFight(double fightT)
    {
        if (!_musters.TryGetValue(fightT, out var arrivals))
            return [];
        return [.. _blue.Champions.Concat(_red.Champions)
            .Where(c => !arrivals.TryGetValue(c.Id, out var a) || a > fightT + LateJoinSeconds)];
    }

    /// <summary>Savaşın varış anları (kill'ler varanlar arasından); çağrı yoksa null (herkes baştan).</summary>
    private IReadOnlyDictionary<string, double>? Arrivals(double fightT) =>
        _musters.TryGetValue(fightT, out var arrivals) ? arrivals : null;
}
