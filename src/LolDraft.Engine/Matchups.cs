namespace LolDraft.Engine;

/// <summary>Bir yuvada bir şampiyonun rakibine üstünlüğü: kim, kime karşı, ne kadar (1 counter, 2 sert counter).</summary>
public sealed record Matchup(ChampionRole Role, string Winner, string Loser, int Tier);

/// <summary>
/// Koridor eşleşmeleri (counter; DENGE.md "Draft'ın ağırlığı"): data/matchups.json'dan, gerçek verinin saf eşleşme
/// etkisi kademeye çevrilmiş (şampiyonların genel gücü çıkarılmış). Koridor kuralı K1 buna bakar (LaneRules).
/// Tabloda olmayan ikili nötr (0): seyrek eşleşme ya da rol dışı. <see cref="None"/>: hiç eşleşme yok (testler).
/// Örnek: (Top, Kled, Olaf, 2) → Tier(Top, "kled", "olaf") = 2, Tier(Top, "olaf", "kled") = −2.
/// </summary>
public sealed class Matchups
{
    public const int MaxTier = 2;

    // (yuva, şampiyon, rakip) → kademe, şampiyonun gözünden (eksi: rakip counter'lıyor). Her ikili iki yönde yazılı.
    private readonly Dictionary<(ChampionRole, string, string), int> _tiers = [];

    public Matchups(IEnumerable<Matchup> matchups)
    {
        ArgumentNullException.ThrowIfNull(matchups);
        foreach (var m in matchups)
        {
            if (!Enum.IsDefined(m.Role))
                throw new ArgumentOutOfRangeException(nameof(matchups), m.Role, "Bilinmeyen yuva.");
            if (m.Tier is < 1 or > MaxTier)
                throw new ArgumentOutOfRangeException(nameof(matchups), m.Tier, $"Kademe 1 ile {MaxTier} arasında olmalı.");
            if (m.Winner == m.Loser)
                throw new ArgumentException($"{m.Winner}: kendisiyle eşleşme olmaz.", nameof(matchups));
            if (!_tiers.TryAdd((m.Role, m.Winner, m.Loser), m.Tier) || !_tiers.TryAdd((m.Role, m.Loser, m.Winner), -m.Tier))
                throw new ArgumentException($"{m.Role} {m.Winner} / {m.Loser}: ikili iki kez yazılmış.", nameof(matchups));
        }
    }

    public static Matchups None { get; } = new([]);

    /// <summary>Tablodaki ikili sayısı.</summary>
    public int Count => _tiers.Count / 2;

    /// <summary>Şampiyonun bu yuvada rakibine üstünlüğü: −2..2 (0 nötr ya da bilinmiyor).</summary>
    public int Tier(ChampionRole role, string champion, string opponent) =>
        _tiers.TryGetValue((role, champion, opponent), out var tier) ? tier : 0;
}
