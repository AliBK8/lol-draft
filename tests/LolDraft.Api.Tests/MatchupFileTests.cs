using System.Text;
using LolDraft.Engine;
using LolDraft.Infrastructure.Champions;

namespace LolDraft.Api.Tests;

// Koridor eşleşme dosyasının tek okuyucusu (oyun + denge aracı). Gerçek dosya API her açıldığında okunur (bozuksa
// diğer testler de düşer); burada okuyucunun kuralları ve gerçek dosyanın havuzla tutarlılığı.
public sealed class MatchupFileTests
{
    [Fact]
    public void Gecerli_dosya_iki_yonlu_okunur()
    {
        var table = Parse("""{ "lanes": { "top": [["kled", "olaf", 2, 9.0]], "jg": [["zed", "taliyah", 2, 9.3]], "sup": [["karma", "taric", 1, 3.1]] } }""");

        Assert.Equal(3, table.Count);
        Assert.Equal(2, table.Tier(ChampionRole.Top, "kled", "olaf"));
        Assert.Equal(-2, table.Tier(ChampionRole.Top, "olaf", "kled"));
        Assert.Equal(1, table.Tier(ChampionRole.Support, "karma", "taric"));
        Assert.Equal(2, table.Tier(ChampionRole.Jungle, "zed", "taliyah"));
        Assert.Equal(0, table.Tier(ChampionRole.Mid, "kled", "olaf"));
    }

    [Theory]
    [InlineData("""{ "lanes": { "bot": [["a", "b", 1]] } }""")]              // bilinmeyen koridor (adc olmalı)
    [InlineData("""{ "lanes": { "top": [["a", "b", 3]] } }""")]              // kademe 1-2
    [InlineData("""{ "lanes": { "top": [["a", "b"]] } }""")]                 // kademe eksik
    [InlineData("""{ "lanes": { "top": [["a", "a", 1]] } }""")]              // kendisiyle
    [InlineData("""{ "lanes": { "top": [["a", "b", 1], ["b", "a", 1]] } }""")]   // aynı ikili iki kez
    public void Bozuk_dosya_reddedilir(string json) =>
        Assert.Throws<InvalidDataException>(() => Parse(json));

    [Fact]
    public void Gomulu_dosyadaki_her_sampiyon_havuzda()
    {
        using var stream = typeof(MatchupFile).Assembly.GetManifestResourceStream("champions.json")!;
        var pool = ChampionFile.Parse(stream).Select(c => c.Id.Value).ToHashSet();
        using var matchups = typeof(MatchupFile).Assembly.GetManifestResourceStream("matchups.json")!;
        using var reader = new StreamReader(matchups);
        var ids = System.Text.Json.JsonDocument.Parse(reader.ReadToEnd()).RootElement.GetProperty("lanes")
            .EnumerateObject().SelectMany(lane => lane.Value.EnumerateArray())
            .SelectMany(row => new[] { row[0].GetString()!, row[1].GetString()! });

        Assert.Empty(ids.Where(id => !pool.Contains(id)).Distinct());
        Assert.True(MatchupFile.LoadEmbedded().Count > 500);
    }

    private static Matchups Parse(string json) => MatchupFile.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)));
}
