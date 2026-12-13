using LolDraft.Engine.Events;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Kule baskısı (DESIGN.md §4.11 C): anlatıcı dakikasında koridordaki kişi sayıları (harita düzenine göre, müsait
/// olanlar: ölü ya da nehir çatışması, objektif, kuşatma, gank'taki yok) kule ihtimaline döner. Boş koridor ya da sayı
/// üstünlüğü kule getirebilir; eşitlikte koridorda altınca önde olan (LaneLeadTowerChance) ya da K6 poke itişi
/// (TryPokePush). Ayrıca savaş sonrası itiş ve split kulesi.
/// </summary>
internal sealed partial class MatchRun
{
    private const int TowersPerLane = 3;
    private const double TowerValue = 4;
    private const double InhibitorValue = 6;

    // Koridor fırsatı dk ≥ 14'te (plakalar bitince); koridorda önde olmak gerekmez, rakibin yokluğu yeter.
    private const int TowerMinMinute = 14;

    // Meşguliyet: savaşa katılan 25 sn, gank'a giden support 20 sn koridorundan uzak sayılır.
    private const double AwayAfterFightSeconds = 25;
    private const double AwayAfterRoamSeconds = 20;

    // Savaş sonrası itiş: savaştan 12 sn sonra kaybedenlerden en az 2 kişi ölüyse kazanan yakındaki kuleyi alır.
    private const double PostFightPushDelay = 12;
    private const int PostFightMinDead = 2;

    // [taraf, koridor]: o tarafın o koridorda yıktığı kule sayısı (0 dış, 1 iç, 2 inhibitör).
    private readonly int[,] _towersDestroyed = new int[2, Lanes.Length];

    // Kim ne zamana kadar koridorundan uzakta. Sadece arama; üzerinde döngü yok, sıra deterministikliği etkilemez.
    private readonly Dictionary<string, double> _awayUntil = [];

    private void MarkAway(IEnumerable<ChampionProfile> champions, double until)
    {
        foreach (var champion in champions)
            _awayUntil[champion.Id] = Math.Max(until, _awayUntil.GetValueOrDefault(champion.Id));
    }

    // Koridorda mı (konumlu simülasyon, §17.12): yaşıyor, başka yerde meşgul değil (dünyada boşta, eski meşguliyet
    // işareti de bitmiş) ve evinde: düzenin koridorunun ön hattında ya da oraya en fazla 3 sn (~40 birim). Ormancı (koridoru yoksa)
    // boştaysa ormanında müsait. Savaştan dönen, yeni doğup yürüyen, recall'dan gelen koridorunda sayılmaz.
    private bool IsInLane(ChampionProfile champion, double t)
    {
        if (!_deaths.IsAlive(champion, t) || _awayUntil.GetValueOrDefault(champion.Id) > t || _world.ModeAt(champion.Id, t) != Movement.Mode.Idle)
            return false;
        return HomeNode(champion.Id) is not { } home || _world.SecondsTo(champion.Id, t, home) <= AtHomeSeconds;
    }

    // Evine bu kadar sn yakın olan koridorunda sayılır (kule düşüp ön hat kayarken kısa yürüyüş). Daha uzaktaki fiziksel
    // olarak koridorda değil (nehirde, ormanda yürüyor).
    private const double AtHomeSeconds = 3;

    // Kule baskısı (DESIGN.md §4.11 C): koridordaki kişi sayıları (harita düzenine göre, müsait olanlar) kule ihtimaline
    // döner. Karşıda kimse yoksa 1 kişi %35, her ek kişi +%20 (en fazla %85); savunan varsa sadece sayı üstünlüğüyle,
    // fark başına %15 (en fazla %60); eşitlik ya da azınlıkta kule yok. İçerideki kule daha zor: dış ×1, iç ×0,7,
    // inhibitör ×0,5 (kapı yavaş açılır, kuşatma geç gelir).
    // Örnekler: top tek başına boş koridorda dış kule %35, iç %24,5. Grup (5) tek savunana karşı mid'de dış %60, iç %42.
    private const double EmptyLaneTowerChance = 0.25;
    private const double EmptyLaneChancePerExtra = 0.15;
    private const double EmptyLaneMaxChance = 0.6;
    private const double OutnumberChancePerPlayer = 0.15;
    private const double OutnumberMaxChance = 0.5;
    private static readonly double[] TierFactor = [1, 0.5, 0.35];

    internal static double TowerChance(int ours, int theirs, int tier)
    {
        if (ours == 0 || ours <= theirs)
            return 0;
        var chance = theirs == 0
            ? Math.Min(EmptyLaneTowerChance + EmptyLaneChancePerExtra * (ours - 1), EmptyLaneMaxChance)
            : Math.Min(OutnumberChancePerPlayer * (ours - theirs), OutnumberMaxChance);
        return chance * TierFactor[tier];
    }

    // Koridoru kazanan kuleye de basar (§8.81, kullanıcı kararı): karşıda rakip varken (sayıca eşit ya da üstün) önde olanın
    // kişi başı altın farkı (koridordakilerin ortalaması) 500+ ise +%10, 1.500+ ise +%20; kule katmanıyla azalır. Eskiden
    // eşitlikte kule hiç yoktu: koridoru ezen CS ve kill alıyor, kuleye dokunamıyordu (erken comp kuşatma şartını
    // sağlayamıyordu, DENGE.md). Boş koridorda ek yok (ihtimal zaten yüksek). 14. dk'dan sonra koridorlar çoğu zaman
    // boş ya da dağınık (bakışların %60'ında taraf yok): 1.000 / 2.000 → %5 / %10 maç başı 0,07 kule getiriyordu, bu
    // değerler 0,3. Örnek: 16. dk Renekton 1'e 1 Kayle'dan 1.600 önde → dış kule %20 (önce %0); 2'ye 1'de 600 önde →
    // %15 + %10 = %25.
    private const double LaneLeadSmall = 500;
    private const double LaneLeadLarge = 1500;
    private const double LaneLeadSmallChance = 0.10;
    private const double LaneLeadLargeChance = 0.20;

    internal static double LaneLeadTowerChance(int ours, int theirs, int tier, double goldLeadPerPlayer)
    {
        if (theirs == 0 || ours < theirs || goldLeadPerPlayer < LaneLeadSmall)
            return 0;
        var chance = goldLeadPerPlayer >= LaneLeadLarge ? LaneLeadLargeChance : LaneLeadSmallChance;
        return chance * TierFactor[tier];
    }

    // Koridordaki iki grubun kişi başı altın farkı (bizim ortalama − onların ortalaması); biri boşsa 0.
    private double LaneGoldLeadPerPlayer(IReadOnlyList<ChampionProfile> ours, IReadOnlyList<ChampionProfile> theirs, double t) =>
        ours.Count == 0 || theirs.Count == 0
            ? 0
            : ours.Average(c => _gold.GoldAt(c, t)) - theirs.Average(c => _gold.GoldAt(c, t));

    // Kuleyi yıkar: sıradaki kule (dış → iç → inhibitör).
    // scored: koridor fırsatı kendi puanını getirir (koridor kategorisine +4, inhibitör +6). Savaş sonrası kule ise
    // kazanılan savaşın görünür sonucudur; puanı objektif değerinde zaten var, ayrıca eklenmez (kartopunu büyütmesin).
    // takers: kuleyi yıkan grup (takas, §8.59); verilmezse koridorun oyuncuları.
    private void TakeTower(TeamSide side, Lane lane, double t, string text, bool scored, IReadOnlyList<ChampionProfile>? takers = null)
    {
        var tier = _towersDestroyed[(int)side, (int)lane]++;
        if (scored)
            _scores.Add(LaneCategory(lane), side.Sign() * (tier == 2 ? InhibitorValue : TowerValue));
        GiveTowerGold(side, lane, takers);
        _events.Add(new TowerEvent(t, $"{text} {TowerName(tier)} yıktı", side, lane, tier));
        _world.HomeChanged(t);
    }

    /// <summary>
    /// Kule yürüyerek (konumlu simülasyon, §17.12): kuleyi alacak olanlar (verilmezse koridorda bulunanlar) sıradaki
    /// kuleye yürür, kule ilk varanla düşer. Arada kule düştüyse ya da yürüyenlerin hepsi öldüyse düşmez; kimse yoksa hiç.
    /// Örnek: mid'de 2'ye 1, fırsat tuttu: iki mid laner ön hattan kırmızı dış kuleye 5 sn yürür, kule 5 sn sonra düşer.
    /// </summary>
    /// <param name="walkers">Kuleye yürüyenler; verilmezse koridorda bulunanlar.</param>
    /// <param name="goldTakers">Kule altınının "yıkan grubu" (MatchRun.Gold.cs); verilmezse koridorun oyuncuları (eski kural).</param>
    private void TakeTowerOnFoot(TeamSide side, Lane lane, double t, string text, bool scored,
        IReadOnlyList<ChampionProfile>? walkers = null, IReadOnlyList<ChampionProfile>? goldTakers = null)
    {
        var group = (walkers ?? PresentIn(side, lane, t)).Where(c => _deaths.IsAlive(c, t)).ToList();
        var tier = _towersDestroyed[(int)side, (int)lane];
        if (group.Count == 0 || tier >= TowersPerLane)
            return;
        var node = Node($"{Name(side.Opponent())}-{Name(lane)}-{tier}");
        var arrivals = new List<(double T, ChampionProfile Champion)>();
        foreach (var c in group)
        {
            var arrival = t + _world.SecondsTo(c.Id, t, node);
            _world.Send(c.Id, t, node, arrival + TowerStaySeconds);
            arrivals.Add((arrival, c));
        }

        // Kule biri gerçekten dibine vardığında düşer: ilk varan yolda öldüyse ya da yeni bir görevle (çağrı) yön
        // değiştirdiyse sıradaki varanı bekler; kimse varmazsa düşmez.
        arrivals.Sort((a, b) => a.T.CompareTo(b.T));
        TowerFallsOnArrival(side, lane, tier, node, text, scored, goldTakers, arrivals, 0);
    }

    private void TowerFallsOnArrival(TeamSide side, Lane lane, int tier, int node, string text, bool scored,
        IReadOnlyList<ChampionProfile>? goldTakers, List<(double T, ChampionProfile Champion)> arrivals, int next)
    {
        if (next >= arrivals.Count)
            return;
        var (at, champion) = arrivals[next];
        AtAnyTime(at, () =>
        {
            if (_towersDestroyed[(int)side, (int)lane] != tier)
                return;
            if (!_deaths.IsAlive(champion, at) || _world.NodeAt(champion.Id, at) != node)
            {
                TowerFallsOnArrival(side, lane, tier, node, text, scored, goldTakers, arrivals, next + 1);
                return;
            }

            TakeTower(side, lane, at, text, scored, goldTakers);
        });
    }

    // Kuleyi alan kule düğümünde bu kadar kalır, sonra evine döner.
    private const double TowerStaySeconds = 3;

    // Anlatıcı anında koridor fırsatı: önce önde olan taraf, sonra diğeri. Kule düştüyse true.
    private bool TryLaneTower(TeamSide ahead, Lane lane, int minute, double t)
    {
        if (minute < TowerMinMinute)
            return false;

        // Önce önde olan taraf, sonra diğeri; zar sadece ihtimal varsa atılır (kule akışı, diğer zarları kaydırmaz).
        foreach (var side in (TeamSide[])[ahead, ahead.Opponent()])
        {
            var tier = _towersDestroyed[(int)side, (int)lane];
            if (tier >= TowersPerLane)
                continue;

            var ours = PresentIn(side, lane, t);
            var rivals = PresentIn(side.Opponent(), lane, t);
            var theirs = rivals.Count;
            var leadChance = LaneLeadTowerChance(ours.Count, theirs, tier, LaneGoldLeadPerPlayer(ours, rivals, t));
            var chance = TowerChance(ours.Count, theirs, tier) + leadChance;
            if (chance > 0 && TowerRng.NextDouble() < chance)
            {
                var how = theirs == 0 ? "" : ours.Count > theirs ? " sayı üstünlüğüyle" : " baskıyla";
                TakeTowerOnFoot(side, lane, t, $"{side.DisplayName()}, {LaneName(lane)} koridorda{how}", scored: true);
                return true;
            }
        }

        return TryPokePush(lane, t);
    }

    // K6 poke itişi (TeamRules.PokePushChance): fırsat yoksa poke'u fazla olan taraf, kendinden biri (düzene göre) koridordaysa
    // savunan oradayken de kuleyi alabilir. Zar sadece şartlar tutunca atılır.
    private bool TryPokePush(Lane lane, double t)
    {
        foreach (var side in (TeamSide[])[TeamSide.Blue, TeamSide.Red])
        {
            var chance = TeamRules.PokePushChance(Team(side).Champions, Team(side.Opponent()).Champions);
            if (chance <= 0 || PresentIn(side, lane, t).Count == 0 || _towersDestroyed[(int)side, (int)lane] >= TowersPerLane)
                continue;

            if (TowerRng.NextDouble() < chance)
            {
                TakeTowerOnFoot(side, lane, t, $"{side.DisplayName()} poke'la {LaneName(lane)} koridorda", scored: true);
                return true;
            }

            return false;
        }

        return false;
    }

    // Objektif savaşından sonra itiş. Kaybedenlerin kaçının öldüğüne, kill'ler çözüldükten sonra (t + 12) bakılır.
    private void SchedulePostFightPush(TeamSide winner, Objective objective, IReadOnlyList<ChampionProfile> losers, double t)
    {
        var pushT = t + PostFightPushDelay;
        At(pushT, () =>
        {
            if (losers.Count(c => !_deaths.IsAlive(c, pushT)) < PostFightMinDead)
                return;

            var lane = PushLane(winner, objective);
            if (lane is { } target)
                TakeTowerOnFoot(winner, target, pushT, $"{winner.DisplayName()} savaşın ardından {LaneName(target)} koridorda", scored: false,
                    AliveAt(winner, pushT));
        });
    }

    // Ejder → bot, Herald → mid, Baron/Elder → en çok kulesi kalmış koridor (eşitlikte mid, top, bot).
    private Lane? PushLane(TeamSide side, Objective objective)
    {
        Lane[] candidates = objective switch
        {
            Objective.Dragon => [Lane.Bot],
            Objective.Herald => [Lane.Mid],
            _ => [Lane.Mid, Lane.Top, Lane.Bot],
        };

        var open = candidates.Where(l => _towersDestroyed[(int)side, (int)l] < TowersPerLane).ToList();
        return open.Count == 0 ? null : open.MinBy(l => _towersDestroyed[(int)side, (int)l]);
    }

    private static string TowerName(int tier) => tier switch
    {
        0 => "dış kuleyi",
        1 => "iç kuleyi",
        2 => "inhibitörü",
        _ => throw new ArgumentOutOfRangeException(nameof(tier)),
    };
}
