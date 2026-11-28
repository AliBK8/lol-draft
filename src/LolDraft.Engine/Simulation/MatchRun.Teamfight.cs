using LolDraft.Engine.Randomness;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Mini savaş (DESIGN.md §4.10 F3): takım savaşının (objektif, son savaş, kuşatma, throw) içi, ölüm ölüm. Kazananı yine
/// savaş ihtimali (<see cref="FightProbability"/>) belirler: denge eğrisi aynı kalır. Savaşın içi 495 dereceli maçın
/// timeline'larından (data-pipeline/07_fights.py, DENGE.md mini savaş):
///   - kaybeden de kill alır: kazananı belli savaşların %74'ünde (en çok 1 kill);
///   - kaybeden kill aldıysa savaşın ilk kill'i ⅓ ihtimalle onun ("savaş döndü": ilk kill'i alan %75 kazanıyor);
///   - ilk düşen çoğunlukla support ya da ormancı, kill'i çoğunlukla ormancı, adc ve mid alır;
///   - arkadan dolanan (§4.11 D) savaşı açar ve arka sırayı (mid, adc) vurur.
/// Örnek: ejder savaşını Mavi kazanır (2 kill), Kırmızı 1 kill alır: Kırmızı'nın Thresh'i Mavi'nin Lulu'sunu indirir,
/// sonra Mavi'nin Lee Sin'i ve Jinx'i iki kill alır; ejder Mavi'nin.
/// </summary>
internal sealed partial class MatchRun
{
    // Kaybedenin kill sayısı (kazananı belli savaşlarda): 0, 1, 2, 3, 4 → %26,1, %55,5, %15,5, %2,5, %0,4.
    // Kazanandan az olacak şekilde kesilir (kazanan 1 kill aldıysa kaybeden 0; 2 aldıysa 0 ya da 1, %32 / %68).
    private static readonly double[] LoserKillWeights = [55, 37, 8];

    // Kaybeden kill aldıysa ilk kill'in onun olma ihtimali (dönen savaşlar %24,6 / kaybedenin kill aldığı %74).
    private const double TurnedFightChance = 1.0 / 3;

    // Rol ağırlıkları, takım sırasıyla (top, jungle, mid, bot, support): ilk düşen, sonrakiler, kill'i alan.
    private static readonly double[] FirstVictimWeights = [12.7, 24.3, 17.5, 19.0, 26.5];
    private static readonly double[] VictimWeights = [14.7, 22.2, 18.0, 21.2, 23.9];
    private static readonly double[] KillerWeights = [15.2, 27.9, 23.3, 27.7, 6.0];

    // Arkadan dolananın kurbanı: arka sıra (mid, adc) üç kat.
    private static readonly double[] FlankVictimWeights = [1, 1, 3, 3, 1];

    // Savaş kill'leri (DESIGN.md §4.5): kazananın yaşayanları kaybedenin yaşayanlarından 1..max kişi keser, kaybeden de
    // birkaç kill alabilir. Katılımcılar ve kill sayıları savaş anında; kill'ler 1,5 sn arayla t+2'den, her biri kendi
    // anında yaşayanlar arasından.
    // absent: savaşta olmayanlar (split). opener: kazananın arkadan dolananı; varsa ilk kill onun.
    // trades: kaybeden de kill alabilir mi (açık alandaki objektif ve son savaş). Kuşatma ve throw üste verilen kesin
    // savaş: kaybeden kill almaz (takaslı ilk denemede altın farkı sıkışıp kuşatma %55 → %44'e düştü, DENGE.md).
    // Zar sırası: kazananın kill sayısı, kaybedenin kill sayısı, (kaybeden kill aldıysa) dönen savaş mı, sıralama
    // (karıştırma), sonra her kill'de kurban ve katil.
    private void ScheduleFightKills(IRandomSource rng, TeamSide winner, double t, int maxKills,
        IReadOnlyCollection<ChampionProfile>? absent = null, ChampionProfile? opener = null, bool trades = false)
    {
        var loser = winner.Opponent();
        var winners = AliveAt(winner, t).Except(absent ?? []).ToList();
        var losers = AliveAt(loser, t).Except(absent ?? []).ToList();
        var winnerKills = Math.Min(losers.Count, 1 + rng.NextIndex(maxKills));
        if (winnerKills == 0 || winners.Count == 0)
            return;

        // Kaybeden kazananın hepsini düşüremez (savaşı kazanan ayakta kalır) ve kazanandan az kill alır.
        var loserCap = trades ? Math.Min(winnerKills - 1, winners.Count - 1) : 0;
        var loserKills = Math.Min(loserCap, Pick(LoserKillWeights[..Math.Min(LoserKillWeights.Length, loserCap + 1)], rng.NextDouble()));

        // Ölüm sırası: kazananın kill'leri (true) ve kaybedeninkiler (false). Dönen savaşta ilk kill kaybedenin; kalanlar
        // karışık (Fisher-Yates). Arkadan dolanan varsa savaşı o açar.
        var order = new List<bool>();
        var turned = loserKills > 0 && opener is null && rng.NextDouble() < TurnedFightChance;
        var rest = Enumerable.Repeat(true, winnerKills - (turned ? 0 : 1)).Concat(Enumerable.Repeat(false, loserKills - (turned ? 1 : 0))).ToList();
        for (var i = rest.Count - 1; i > 0; i--)
        {
            var j = rng.NextIndex(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }

        order.Add(!turned);
        order.AddRange(rest);

        for (var i = 0; i < order.Count; i++)
        {
            var killT = t + 2 + i * KillInterval;
            var byWinner = order[i];
            var first = i == 0;
            var flank = first && byWinner && opener is not null;
            At(killT, () => PlayFightKill(rng, byWinner ? winner : loser, byWinner ? winners : losers,
                byWinner ? losers : winners, killT, first, flank ? opener : null));
        }
    }

    // Bir savaş kill'i: kurban rol ağırlığıyla kurbanın takımının yaşayanlarından, katil rol ağırlığıyla katilin takımının
    // yaşayanlarından (arkadan dolanan varsa o). Aradaki olaylarda biri öldüyse yaşayanlardan seçilir; kimse yoksa düşer.
    private void PlayFightKill(IRandomSource rng, TeamSide side, IReadOnlyList<ChampionProfile> killers,
        IReadOnlyList<ChampionProfile> victims, double t, bool first, ChampionProfile? flanker)
    {
        var aliveVictims = victims.Where(c => _deaths.IsAlive(c, t)).ToList();
        var aliveKillers = killers.Where(c => _deaths.IsAlive(c, t)).ToList();
        if (aliveVictims.Count == 0 || aliveKillers.Count == 0)
            return;

        var victimWeights = flanker is not null ? FlankVictimWeights : first ? FirstVictimWeights : VictimWeights;
        var victim = aliveVictims[Pick([.. aliveVictims.Select(c => victimWeights[_slotOf[c.Id]])], rng.NextDouble())];
        var killer = flanker is not null && _deaths.IsAlive(flanker, t)
            ? flanker
            : aliveKillers[Pick([.. aliveKillers.Select(c => KillerWeights[_slotOf[c.Id]])], rng.NextDouble())];
        var text = killer == flanker
            ? $"{killer.Name} arkadan dolandı, {victim.Name} düştü"
            : $"Takım savaşında {victim.Name} düştü, kill {killer.Name} aldı";
        Kill(side, killer, victim, t, text, assists: aliveKillers.Where(c => c != killer).ToList());
    }
}
