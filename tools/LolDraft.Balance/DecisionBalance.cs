using LolDraft.Engine;
using LolDraft.Engine.Events;

namespace LolDraft.Balance;

/// <summary>
/// Karar anı ölçümü (--decisions, DESIGN.md §4.10 ②): her karar anında iki takım da yazı-turayla seçer, maç parça parça
/// oynanır (Play → cevap → baştan Play), oyunun sunucudaki akışının aynısı. Her kararın sonucu, karar anındaki altın
/// durumuna göre (karar verenin gözünden: önde / başa baş / geride) maçın kazananına yazılır; karar türü türü ayrı.
/// Hedef: baskın seçenek yok, doğru seçim duruma bağlı (önde olan savaşı, geride olan takası sevmeli).
/// Bir maçtaki kararlar birbirinden bağımsız değil (aynı maç): oranlar yön gösterir, hata payı iyimser.
/// </summary>
internal sealed class DecisionStats
{
    private const double LeadGold = 1500;
    private static readonly string[] Buckets = ["önde (1.500+)", "başa baş", "geride (1.500+)"];
    private static readonly DecisionKind[] Kinds = Enum.GetValues<DecisionKind>();

    // [tür, durum, benim seçimim, rakibin seçimi] (seçim: türün seçenek listesindeki sırası): karar sayısı, kazandığım.
    private readonly int[,,,] _games = new int[Kinds.Length, 3, 2, 2];
    private readonly int[,,,] _wins = new int[Kinds.Length, 3, 2, 2];
    private readonly int[] _decisions = new int[Kinds.Length];
    // Tek taraflı ejder takası (biri savaş, biri takas): takas eden takımın o saniyede aldığı kule sayısı → kaç kez (§8.59).
    private readonly int[] _tradeTowers = new int[4];
    private int _matches;
    private double _minuteSum;

    /// <summary>Maçı kararlarıyla oynar; her karar anında iki tarafın seçimi <paramref name="random"/>'dan.</summary>
    public void Play(IMatchSimulator simulator, MatchInput input, Random random)
    {
        var answers = new List<DecisionAnswer>();
        var leads = new List<double>();
        var kinds = new List<DecisionKind>();
        var deciders = new List<TeamSide?>();
        var fightTimes = new List<double>();
        var progress = simulator.Play(input);
        while (progress.Pending is not null)
        {
            // Karar anındaki altın farkı (Mavi − Kırmızı): son dakika karesinden.
            var frame = progress.GoldFrames[^1];
            leads.Add(frame.Champions.Sum(c => c.Side == TeamSide.Blue ? c.Gold : -c.Gold));
            var options = Decisions.Options(progress.Pending.Kind);
            answers.Add(new DecisionAnswer(options[random.Next(options.Count)], options[random.Next(options.Count)]));
            kinds.Add(progress.Pending.Kind);
            deciders.Add(progress.Pending.Decider);
            fightTimes.Add(progress.Pending.FightT);
            progress = simulator.Play(new MatchInput(input.Blue, input.Red, input.Seed, input.BluePlan, input.RedPlan, answers));
        }

        var result = progress.Result!;
        var blueWon = result.End.Winner == TeamSide.Blue;
        for (var i = 0; i < answers.Count; i++)
        {
            _decisions[(int)kinds[i]]++;
            // Tek taraflı karar (§8.64): sadece seçen takımın gözünden; rakibin sütunu yok (ilk sütuna yazılır).
            if (deciders[i] is { } decider)
            {
                var first = Decisions.Options(kinds[i])[0];
                if (decider == TeamSide.Blue)
                    Record(kinds[i], leads[i], answers[i].Blue, first, blueWon);
                else
                    Record(kinds[i], -leads[i], answers[i].Red, first, !blueWon);
                continue;
            }

            Record(kinds[i], leads[i], answers[i].Blue, answers[i].Red, blueWon);
            Record(kinds[i], -leads[i], answers[i].Red, answers[i].Blue, !blueWon);

            if (kinds[i] == DecisionKind.Dragon && answers[i].Blue != answers[i].Red && fightTimes[i] < result.End.Minute * 60)
            {
                var trader = answers[i].Blue == DecisionOption.Trade ? TeamSide.Blue : TeamSide.Red;
                var t = fightTimes[i];
                var towers = result.Events.OfType<TowerEvent>().Count(e => e.T == t && e.Side == trader && e.Text.Contains("takasta"));
                _tradeTowers[Math.Min(towers, _tradeTowers.Length - 1)]++;
            }
        }

        _matches++;
        _minuteSum += result.End.Minute;
    }

    private void Record(DecisionKind kind, double lead, DecisionOption mine, DecisionOption theirs, bool won)
    {
        var options = Decisions.Options(kind);
        var (k, m, t) = ((int)kind, Index(options, mine), Index(options, theirs));
        var bucket = lead >= LeadGold ? 0 : lead <= -LeadGold ? 2 : 1;
        _games[k, bucket, m, t]++;
        if (won)
            _wins[k, bucket, m, t]++;
    }

    private static int Index(IReadOnlyList<DecisionOption> options, DecisionOption option)
    {
        for (var i = 0; i < options.Count; i++)
        {
            if (options[i] == option)
                return i;
        }

        throw new ArgumentOutOfRangeException(nameof(option));
    }

    public void Print(TextWriter w)
    {
        w.WriteLine($"## Karar anları ({_matches} maç, ortalama süre {_minuteSum / _matches:0.0} dk; seçimler yazı-tura)");
        w.WriteLine("  Karar verenin kazanma oranı, karar anındaki altın durumuna göre (satır: benim seçimim, sütun: rakibin)");
        foreach (var kind in Kinds)
        {
            var k = (int)kind;
            var options = Decisions.Options(kind);
            w.WriteLine($"  {KindName(kind)}: maç başı {(double)_decisions[k] / _matches:0.00} karar");
            for (var b = 0; b < Buckets.Length; b++)
            {
                w.WriteLine($"    {Buckets[b]}");
                if (Decisions.IsOneSided(kind))
                {
                    // Tek taraflı: satır seçenin seçimi, tek hücre.
                    for (var m = 0; m < 2; m++)
                        w.WriteLine($"      {Name(options[m]),-8} {BalanceReport.Pct(_wins[k, b, m, 0], _games[k, b, m, 0])}{BalanceReport.Margin(_wins[k, b, m, 0], _games[k, b, m, 0])} ({_games[k, b, m, 0]})");
                    continue;
                }
                w.WriteLine($"      {"",-8} {"rakip " + Name(options[0]),-22} {"rakip " + Name(options[1]),-22} toplam");
                for (var m = 0; m < 2; m++)
                {
                    string Cell(int t) => $"{BalanceReport.Pct(_wins[k, b, m, t], _games[k, b, m, t])}{BalanceReport.Margin(_wins[k, b, m, t], _games[k, b, m, t])} ({_games[k, b, m, t]})";
                    var (games, wins) = (_games[k, b, m, 0] + _games[k, b, m, 1], _wins[k, b, m, 0] + _wins[k, b, m, 1]);
                    w.WriteLine($"      {Name(options[m]),-8} {Cell(0),-22} {Cell(1),-22} {BalanceReport.Pct(wins, games)}");
                }
            }
        }

        var trades = _tradeTowers.Sum();
        if (trades > 0)
        {
            var mean = (double)_tradeTowers.Select((n, towers) => n * towers).Sum() / trades;
            w.WriteLine($"  Tek taraflı ejder takası ({trades}): takas başına kule {mean:0.00} · 0 kule {BalanceReport.Pct(_tradeTowers[0], trades)}"
                + $" · 1 {BalanceReport.Pct(_tradeTowers[1], trades)} · 2+ {BalanceReport.Pct(_tradeTowers[2] + _tradeTowers[3], trades)}");
        }

        w.WriteLine("  hedef: baskın seçenek yok; doğru seçim duruma bağlı (okuma ödüllenir)");
    }

    private static string KindName(DecisionKind kind) => kind switch
    {
        DecisionKind.Dragon => "Ejder (Elder dahil)",
        DecisionKind.LateGame => "Geç oyun",
        DecisionKind.Chase => "Savaş sonrası (tek taraflı, kazanan seçer)",
        DecisionKind.Ace => "Ace (tek taraflı, ace'i atan seçer)",
        _ => kind.ToString(),
    };

    private static string Name(DecisionOption option) => option switch
    {
        DecisionOption.Fight => "savaş",
        DecisionOption.Trade => "takas",
        DecisionOption.Split => "split",
        DecisionOption.Group => "grup",
        DecisionOption.Chase => "kovala",
        DecisionOption.Push => "kule",
        DecisionOption.Finish => "bitir",
        DecisionOption.Reset => "reset",
        _ => option.ToString(),
    };
}
