using System.Text.Json;
using LolDraft.Engine;

namespace LolDraft.Infrastructure.Champions;

/// <summary>
/// Koridor eşleşme dosyasının (data/matchups.json, veri hattı 10_matchups.py) tek okuyucusu; oyun da denge aracı da
/// bunu kullanır. Biçim: lanes[top|jg|mid|adc|sup] = [[kazanan, kaybeden, kademe, etki], ...] (etki bilgi için).
/// Bozuk kayıt (bilinmeyen koridor, eksik alan, kademe 1-2 dışı, tekrar eden ikili) InvalidDataException: sunucu bozuk
/// tabloyla açılmaz. Şampiyon kimlikleri burada havuza karşı denetlenmez (verisi olmayan ikili zaten nötr); havuzla
/// tutarlılık testte (MatchupFileTests).
/// </summary>
public static class MatchupFile
{
    private const string ResourceName = "matchups.json";

    public static Matchups Parse(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);

        var data = JsonSerializer.Deserialize<MatchupJson>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? throw new InvalidDataException("Eşleşme dosyası boş.");

        var matchups = new List<Matchup>();
        foreach (var (lane, rows) in data.Lanes ?? [])
        {
            var role = ParseLane(lane);
            foreach (var row in rows)
            {
                if (row.Count < 3 || row[0].ValueKind != JsonValueKind.String || row[1].ValueKind != JsonValueKind.String
                    || !row[2].TryGetInt32(out var tier))
                    throw new InvalidDataException($"{lane}: satır [kazanan, kaybeden, kademe, ...] olmalı.");
                matchups.Add(new Matchup(role, row[0].GetString()!, row[1].GetString()!, tier));
            }
        }

        try
        {
            return new Matchups(matchups);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    /// <summary>Derlemeye gömülü data/matchups.json (oyun sunucusu; dosya yolu aranmaz).</summary>
    public static Matchups LoadEmbedded()
    {
        using var stream = typeof(MatchupFile).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"{ResourceName} derlemeye gömülmemiş.");
        return Parse(stream);
    }

    private static ChampionRole ParseLane(string lane) => lane switch
    {
        "top" => ChampionRole.Top,
        "jg" => ChampionRole.Jungle,
        "mid" => ChampionRole.Mid,
        "adc" => ChampionRole.Bot,
        "sup" => ChampionRole.Support,
        _ => throw new InvalidDataException($"Bilinmeyen koridor: {lane} (top, jg, mid, adc, sup)."),
    };

    private sealed record MatchupJson(Dictionary<string, List<List<JsonElement>>>? Lanes);
}
