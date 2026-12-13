namespace LolDraft.Engine.Simulation;

/// <summary>
/// Bir kuralın bir andaki etkisi: hangi kural, kimin lehine, ne kadar, hangi şampiyon yüzünden ve karnedeki metni
/// ("Sert counter: Darius > Kayle").
/// </summary>
internal sealed record RuleEffect(string Rule, TeamSide Side, double Value, ChampionProfile Source, string Text)
{
    /// <summary>Mavi'nin gözünden: Mavi lehine pozitif.</summary>
    public double Signed => Side.Sign() * Value;
}

/// <summary>
/// Koridor kuralları K1-K2 (DESIGN.md §16.8): draft'tan gelen koridor avantajı, Δ'ya eklenir (K1) ya da Δ'yı
/// yumuşatır (K2). Saf: sadece şampiyonlara, eşleşme tablosuna ve dakikaya bakar, zar atmaz.
/// Eski K3 (suikastçı all-in, dalga temizliği) ve K4 (bot engage) kalktı: gerçek eşleşme verisi (K1) onları da içerir
/// (kullanıcı kararı, 2026-12-12; DENGE.md "Draft'ın ağırlığı").
/// </summary>
internal static class LaneRules
{
    // Lane fazı: kurallar aksi belirtilmedikçe dk < 14.
    private const int LanePhaseEnd = 14;

    // K1 Koridor eşleşmesi (counter): data/matchups.json'daki kademe (Matchups) → koridor fazında dakika başı Δ.
    //   counter (kademe 1) +0,4/dk · sert counter (kademe 2) +0,8/dk; bot'ta adc vs adc ve destek vs destek ayrı ayrı.
    // Gerçek veri yön verir (kim kimi yener), büyüklüğü hedef belirler: sert counter koridoru ~%65-70 kazandırır,
    // 14. dk'da +600-900 altın (DENGE.md "Draft'ın ağırlığı").
    // Örnek: top Kled vs Olaf (sert) → Kled'e +0,8/dk; bot Caitlyn vs Nilah (counter) + Karma vs Taric (counter) → +0,8.
    private const double CounterBonus = 0.4;
    private const double HardCounterBonus = 0.8;

    // K1 orman (2026-12-13, §8.80-8.81): ormancı eşleşmesi orman akışına (_jungleDelta) aynı lane fazında, koridorun
    // 3/4'ü. 0,2 / 0,4 (yarısı) maça zayıf yansıyordu (lehine olan %50,9, koridor %52,7); kullanıcı kararı: koridordan
    // düşük kalsın. Counter +0,3/dk · sert counter +0,6/dk. İstiladaki payı MatchRun.Invade.cs'te (kim girer, çatışma).
    private const double JungleCounterBonus = 0.3;
    private const double JungleHardCounterBonus = 0.6;

    // K2 Tank tamponu (üst, orta): koridorda tank (ana sınıf) varsa Δ × 0,7; iki tarafta da olsa bir kez.
    private const double TankDamping = 0.7;

    /// <summary>
    /// Koridordaki şampiyonlar: üst/orta tek kişi, bot (adc, destek). K1 etkileri: üst/orta bir, bot en fazla iki.
    /// </summary>
    public static IReadOnlyList<RuleEffect> Effects(
        Lane lane, IReadOnlyList<ChampionProfile> blue, IReadOnlyList<ChampionProfile> red, int minute, Matchups matchups)
    {
        var effects = new List<RuleEffect>();
        if (minute >= LanePhaseEnd)
            return effects;

        switch (lane)
        {
            case Lane.Top:
                Matchup(ChampionRole.Top, blue[0], red[0], matchups, effects);
                break;
            case Lane.Mid:
                Matchup(ChampionRole.Mid, blue[0], red[0], matchups, effects);
                break;
            default:
                Matchup(ChampionRole.Bot, blue[0], red[0], matchups, effects);
                Matchup(ChampionRole.Support, blue[1], red[1], matchups, effects);
                break;
        }

        return effects;
    }

    /// <summary>K1 orman: iki ormancının eşleşmesi, lane fazında orman akışına (en fazla bir etki).</summary>
    public static IReadOnlyList<RuleEffect> JungleEffects(ChampionProfile blue, ChampionProfile red, int minute, Matchups matchups)
    {
        var effects = new List<RuleEffect>();
        if (minute < LanePhaseEnd)
            Matchup(ChampionRole.Jungle, blue, red, matchups, effects);
        return effects;
    }

    /// <summary>
    /// K2: koridor Δ'sının çarpanı (1 = etkisiz). Etki karne için: tamponu sağlayan tank ve tarafı (değeri 0; etkisi
    /// çarpan, toplanmaz).
    /// </summary>
    public static (double Factor, RuleEffect? Effect) Damping(
        Lane lane, IReadOnlyList<ChampionProfile> blue, IReadOnlyList<ChampionProfile> red, int minute)
    {
        if (lane == Lane.Bot || minute >= LanePhaseEnd)
            return (1, null);

        var tank = new[] { blue[0], red[0] }.FirstOrDefault(c => c.PrimaryClass == ChampionClass.Tank);
        if (tank is null)
            return (1, null);

        var side = tank == blue[0] ? TeamSide.Blue : TeamSide.Red;
        return (TankDamping, new RuleEffect("K2", side, 0, tank, $"Tank koridoru sakinleştirdi ({tank.Name})"));
    }

    // K1: kademe kimin lehineyse o tarafa; nötr ikili etki üretmez. Etkinin şampiyonu counter'ı atan.
    private static void Matchup(
        ChampionRole role, ChampionProfile blue, ChampionProfile red, Matchups matchups, List<RuleEffect> effects)
    {
        var tier = matchups.Tier(role, blue.Id, red.Id);
        if (tier == 0)
            return;

        var (side, winner, loser) = tier > 0 ? (TeamSide.Blue, blue, red) : (TeamSide.Red, red, blue);
        var hard = Math.Abs(tier) == Matchups.MaxTier;
        var jungle = role == ChampionRole.Jungle;
        var bonus = jungle
            ? hard ? JungleHardCounterBonus : JungleCounterBonus
            : hard ? HardCounterBonus : CounterBonus;
        var label = (hard, jungle) switch
        {
            (true, true) => "Sert orman counter'ı",
            (false, true) => "Orman counter'ı",
            (true, false) => "Sert counter",
            (false, false) => "Counter",
        };
        effects.Add(new RuleEffect("K1", side, bonus, winner, $"{label}: {winner.Name} > {loser.Name}"));
    }
}
