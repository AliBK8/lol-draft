using LolDraft.Engine.Events;
using LolDraft.Engine.Randomness;

namespace LolDraft.Engine.Simulation;

/// <summary>Orman akışı, gank ve support roam'u (DESIGN.md §4.5 Orman).</summary>
internal sealed partial class MatchRun
{
    // Orman akışı: koridorun yarısı kadar etki, daha az gürültü.
    private const double JunglePowerFactor = 0.05;
    private const double JungleNoiseSigma = 0.3;

    // Gank ayarları.
    private const double GankSideDivisor = 4;
    private const int SupportRoamBeforeMinute = 14;
    private const double SupportRoamChance = 0.45;
    private const double GankSuccessSolo = 0.6;
    private const double GankSuccessWithSupport = 0.75;
    private const double GankWinValueSolo = 4;
    private const double GankWinValueWithSupport = 5;
    private const double GankFailValue = 2;

    // Hareket ipucu: katılımcılar 14 sn önce yola çıkar, olaydan sonra 4 sn kalır.
    private const int GankMoveLead = 14;
    private const int GankMoveTail = 4;

    // Gank pencereleri (dk, dahil; dakika 4 = 3:00-3:59): her pencerede bir gank. Dakika ve saniye pencerenin ilk
    // dakikasında zarla seçilir: gank saat gibi işlemesin (eskiden hep 2:40, 5:40, 8:40...; izleyen bir sonrakini
    // biliyordu). İlk pencere 3:10-3:55: ormancı ilk turunu ~3:15'te bitirir (ön yüzdeki orman programı).
    private static readonly (int From, int To)[] GankWindows = [(4, 4), (6, 7), (9, 10), (12, 13), (17, 18), (23, 24)];
    private const double GankMinSecond = 10;
    private const double GankSecondSpan = 45;

    // Aynı dakikada objektif varsa (savaş 30. sn, 5 sn sürer) gank en erken 50. sn: ormancı 14 sn önce yola çıkar,
    // objektif savaşı bitmeden ayrılmasın.
    private const double GankAfterObjectiveSecond = 50;

    // Pencerenin başında seçilen gank dakikaları → dakika içindeki saniye.
    private readonly Dictionary<int, double> _gankAt = [];

    // Erken baskı planının ek gank dakikaları (normal pencerelerin arası): gank'ı planın takımı atar (Tactics.cs).
    private static readonly int[] ExtraGankMinutes = [8, 11];

    // Orman akışı dakika başında puana yazılır; gank kendi saniyesine kaydolur.
    // Zar sırası: orman gürültüsü, (pencere başındaysa) gank dakikası ve saniyesi, (dk 5) istila,
    // (Erken baskı planı, dk 8 ve 11) Mavi'nin sonra Kırmızı'nın ek gank'ı: olacak mı, saniye.
    // Plan yoksa ek zar yok (Dengeli bit bit aynı).
    private void ScheduleJungle(int minute)
    {
        var t0 = (minute - 1) * 60;
        var powerDiff = EffectivePower(_blue.Jungle, minute, t0) - EffectivePower(_red.Jungle, minute, t0);

        // orman += 0.05 × (G_eff_jg_Mavi − G_eff_jg_Kırmızı) + K1 orman counter'ı (lane fazı, ±0,2 / ±0,4)
        //          + N(0, 0.3) + istila temposu (±1, 3 dk; MatchRun.Invade.cs)
        // Rol dışı ormancı varsa lane fazında gürültü × 1,5 (OffRole).
        var rules = LaneRules.JungleEffects(_blue.Jungle, _red.Jungle, minute, _matchups);
        _jungleDelta = JunglePowerFactor * powerDiff
                       + JungleRng.NextNormal() * JungleNoiseSigma * Volatility(minute, _blue.Jungle, _red.Jungle)
                       + InvadeTempoAt(minute);
        // Sıfırsa eklenmez (tablosuz motor bit bit aynı).
        if (rules.Count > 0)
            _jungleDelta += rules.Sum(e => e.Signed);
        ReportJungleRules(rules, _jungleDelta);
        _scores.Add(ScoreCategory.Jungle, _jungleDelta);

        foreach (var (from, to) in GankWindows)
        {
            if (minute == from)
                _gankAt[from + JungleRng.NextIndex(to - from + 1)] = GankMinSecond + JungleRng.NextDouble() * GankSecondSpan;
        }

        ScheduleInvade(minute, powerDiff);

        if (ExtraGankMinutes.Contains(minute))
        {
            foreach (var side in (TeamSide[])[TeamSide.Blue, TeamSide.Red])
            {
                var chance = Tactics(side).ExtraGankChance;
                if (chance > 0 && JungleRng.NextDouble() < chance)
                    ScheduleGank(minute, GankMinSecond + JungleRng.NextDouble() * GankSecondSpan, powerDiff, side);
            }
        }

        if (_gankAt.TryGetValue(minute, out var second))
            ScheduleGank(minute, second, powerDiff, side: null);
    }

    // side: gank'ı atan belli (Erken baskı'nın ek gank'ı) ya da null (ormancı gücüne göre zar).
    private void ScheduleGank(int minute, double second, double powerDiff, TeamSide? side)
    {
        // Objektifli dakikada aynı zar 50-55'e sıkıştırılır (tek saniyeye yığılmasın).
        if (_objectiveAt.ContainsKey(minute))
            second = GankAfterObjectiveSecond + (second - GankMinSecond) / GankSecondSpan * (60 - 5 - GankAfterObjectiveSecond);
        var t = (minute - 1) * 60 + second;
        At(t, () => PlayGank(minute, t, powerDiff, side, GankRetries));
    }

    // Ormancı fırsat kollar: gank başlarken ormancı müsait değilse ya da koridorda kurban yoksa (recall'dan, ölümden
    // dönüyor), ya da varışta kurban gitmişse, 15 sn sonra yeniden bakar; en fazla 2 kez. Atan taraf aynı, koridor
    // yeniden seçilir. Objektif çağrısından sonra ormancı görevde olduğu için yeniden deneme kendiliğinden biter.
    // Örnek: gank 6:20, mid recall'dan dönüyor → 6:35 yeniden: bot'ta adc koridorunda → gank bot'a.
    private const int GankRetries = 2;
    private const double GankRetrySeconds = 15;

    private void RetryGank(double t, double powerDiff, TeamSide side, int retries)
    {
        if (retries <= 0)
            return;
        var retryT = t + GankRetrySeconds;
        AtAnyTime(retryT, () => PlayGank((int)(retryT / 60) + 1, retryT, powerDiff, side, retries - 1));
    }

    // Zar sırası: (atan belli değilse) taraf, koridor, (şartlar tutarsa) support katılımı, başarı.
    private void PlayGank(int minute, double t, double powerDiff, TeamSide? forcedSide, int retries)
    {
        // Gank'ı atan taraf: p_Mavi = clamp(1 / (1 + e^(−(G_eff_jg farkı)/4))). Eşit ormancıda %50.
        // Prototipte sıkıştırılmıyordu (fark 9'da ~%90.5); her olay ihtimali gibi %10-%90.
        var blueProbability = Probability.Clamp(Probability.Logistic(powerDiff / GankSideDivisor));
        var side = forcedSide ?? (JungleRng.NextDouble() < blueProbability ? TeamSide.Blue : TeamSide.Red);

        // Koridor: üçü eşit. Bot baskısı planında bot'a ~%73 (uyumla 0,63-0,83), kalan top ve mid'e eşit.
        var botShare = Tactics(side).BotGankShare;
        var lane = botShare > 0
            ? JungleRng.NextDouble() < botShare ? Lane.Bot : JungleRng.NextIndex(2) == 0 ? Lane.Top : Lane.Mid
            : Lanes[JungleRng.NextIndex(Lanes.Length)];
        var team = Team(side);
        var jungler = team.Jungle;
        var support = team.Support;

        // Koridorda yaşayan ilk rakip hedeftir; kimse yoksa ya da ormancı ölüyse gank olmaz. Koridorda kim var, harita
        // düzenine göre (DESIGN.md §4.11; 14. dk'dan önce herkes kendi koridorunda, bot'ta önce adc).
        // Konumlu simülasyon (§17.12): hedef o an koridorunda olan rakip; ormancı da müsait olmalı (ormanında ya da
        // düzenin koridorunda, savaşta / yolda değil).
        var victim = Team(side.Opponent()).Champions.FirstOrDefault(c => Post(c) == lane && IsInLane(c, t));
        if (victim is null || !_deaths.IsAlive(jungler, t) || _world.ModeAt(jungler.Id, t) != Movement.Mode.Idle)
        {
            RetryGank(t, powerDiff, side, retries);
            return;
        }

        // Support sadece lane fazında ve bot dışındaki koridora katılır (bot'ta zaten orada).
        // Kısa devre sırası önemli: önceki şartlardan biri tutmazsa zar atılmaz (JS && ile aynı).
        var withSupport = minute < SupportRoamBeforeMinute
                          && lane != Lane.Bot
                          && _deaths.IsAlive(support, t)
                          && JungleRng.NextDouble() < SupportRoamChance;

        // Gank yürüyerek (§17.12): ormancı (ve support) şimdi yola çıkar; gank varışta çözülür. Başarı zarı şimdi atılır
        // (ormancının zar sırası aynı), sonucu varıştaki duruma göre.
        var front = FrontNode(lane);
        var arrival = t + _world.SecondsTo(jungler.Id, t, front);
        var supportArrival = withSupport ? t + _world.SecondsTo(support.Id, t, front) : double.PositiveInfinity;
        var roll = JungleRng.NextDouble();
        _world.Send(jungler.Id, t, front, arrival + GankMoveTail);
        if (withSupport)
            _world.Send(support.Id, t, front, Math.Max(arrival, supportArrival) + GankMoveTail);
        var supportInTime = withSupport && supportArrival <= arrival + GankSupportLate;
        AtAnyTime(arrival, () =>
        {
            if (!ResolveGank(side, lane, jungler, support, victim, supportInTime, roll, arrival, arrival - t))
                RetryGank(arrival, powerDiff, side, retries);
        });
    }

    // Support gank'a ormancıdan en fazla bu kadar sn sonra varırsa gank'ta sayılır.
    private const double GankSupportLate = 3;

    // Gank varışta: kurban hâlâ koridorunda değilse (öldü, recall, savaşa gitti) gank olmaz, yazılmaz (false: ormancı
    // yeniden kollar).
    private bool ResolveGank(TeamSide side, Lane lane, ChampionProfile jungler, ChampionProfile support, ChampionProfile victim,
        bool withSupport, double roll, double t, double walked)
    {
        // Yürüyüş sırasında düzen değiştiyse kurban başka koridora geçmiş olabilir: o koridorda değilse gank yok.
        if (!_deaths.IsAlive(jungler, t) || Post(victim) != lane || !IsInLane(victim, t))
            return false;
        string[] parts = withSupport ? [jungler.Id, support.Id] : [jungler.Id];
        _events.Add(new MoveEvent(t, "", parts, lane, River: null, (int)Math.Ceiling(walked), GankMoveTail));

        // Başarı: tek başına %60, support'la %75; K7: ± %5 × (gelenlerin pick toplamı − hedefin mob'u), ±%15.
        // Örnek: Lee Sin (pick 3) Kayle'a (mob 1) tek başına → %70.
        var gankers = withSupport ? new[] { jungler, support } : [jungler];
        var pickBonus = TeamRules.GankPickBonus(gankers, victim);
        ReportGankRule(side, jungler, pickBonus);
        var success = (withSupport ? GankSuccessWithSupport : GankSuccessSolo) + pickBonus;
        // Bot baskısı planı: bot'a gank +%10 (uyumla ölçekli).
        if (lane == Lane.Bot && Tactics(side).BotGankSuccessBonus > 0)
            success += Tactics(side).BotGankSuccessBonus;
        if (roll < success)
        {
            _scores.Add(ScoreCategory.Jungle, side.Sign() * (withSupport ? GankWinValueWithSupport : GankWinValueSolo));
            var text = withSupport
                ? $"{jungler.Name} ve {support.Name} {LaneName(lane)} koridora baskın yaptı, {victim.Name} düştü"
                : $"{jungler.Name} {LaneName(lane)} koridora gank attı, {victim.Name} düştü";
            Kill(side, jungler, victim, t, text, lane, assists: withSupport ? [support] : []);
        }
        else
        {
            _scores.Add(ScoreCategory.Jungle, -side.Sign() * GankFailValue);
            var who = withSupport ? $"{jungler.Name} ve {support.Name}" : jungler.Name;
            _events.Add(new GankFailEvent(t, $"{who} {LaneName(lane)} koridorda boşa gitti", side, lane));
        }

        return true;
    }
}
