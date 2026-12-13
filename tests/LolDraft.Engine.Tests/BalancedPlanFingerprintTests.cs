using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LolDraft.Engine.Tests;

/// <summary>
/// Oyun planı (DESIGN.md §4.10) "Dengeli" düğmelere dokunmaz: plansız (Dengeli × Dengeli) maç, plan kodu eklenmeden
/// önceki motorla bit bit aynı. Parmak izi plan kodundan önce alındı (2026-11-24, b49a6ac). Bu test kırılırsa ya Dengeli
/// bir şeyi değiştirdi (hata) ya da motor bilerek değişti (o zaman parmak izi yenilenir ve denge yeniden ölçülür).
/// Yenilemeler: 2026-11-27 alt sistem başına zar akışları (DESIGN.md §4.1; davranış aynı, zarlar başka akıştan);
/// 2026-11-27 harita düzeni (§4.11, motor bilerek değişti); 2026-11-27 kule baskısı (§4.11 C); 2026-11-27 konumlu yakalanma + arkadan kapatma (§4.11 D); 2026-11-28 yardım geç gelir (§8.51); 2026-11-28 ejder kararı olayı (§4.10 ②: Savaş × Savaş eski kural, denge raporu bayt bayt aynı);
/// 2026-11-28 mini savaş ve geç oyun kararı (F3, §8.53: motor bilerek değişti); 2026-11-28 kuşatma tipleri (§8.61); 2026-11-28 K10 hafifledi (§8.62); 2026-11-28 Baron'un zamanı (§8.63); 2026-11-28 savaş sonrası ve ace karar olayları (§8.64: varsayılanla olaylar aynı, karar olayları eklendi; denge raporu bayt bayt aynı); 2026-11-28 kapıda 1 ölü yeter (§8.65); 2026-12-01 konumlu simülasyon (§17, §8.72: motor bilerek değişti, savaşa yetişen girer; denge DENGE.md); 2026-12-02 erken comp denge turu (§8.73: ormancı kollar, farm ve kule ayarı, erken kuşatma, savunma 2, eşik eğimi 400); 2026-12-09 kule kuralı (§8.74: ayaktaki rakip kule geçiş yolu değil, kuşatma çağrıdaki koridordan); 2026-12-12 Pick turu (§8.75: objektif öncesi pusu kurbanın yolunda, 24-30 sn önce); 2026-12-12 koridor eşleşmesi (§8.77: K1 artık counter tablosu, K3 ve K4 kalktı); 2026-12-12 takım savaşı kuralları ×1,5 (§8.78: K5 tavanı 3, K10 −1,5 / −2); 2026-12-13 koridoru kazanan kuleye basar + orman counter'ı 0,3 / 0,6 (§8.81); 2026-12-13 ejder yığını d +0,5 + ruh 3 (§8.82); 2026-12-14 kazanma ihtimali 9 haneyle (motor aynı; Windows ve Linux'ta `Math.Exp` son bitte farklıydı, CI §8.45'ten beri kırmızıydı, §8.83).
/// </summary>
public sealed class BalancedPlanFingerprintTests
{
    private const int MatchCount = 100;

    // Match, Even, Stomp, Split × 100 seed: olaylar (tip, saniye, metin), sonuç ve dakika kareleri.
    private const string Expected = "801A2E9F92135DA682938C1279B60D6B31660F83D5022E555DE9DE64CD21E285";

    [Fact]
    public void Dengeli_x_Dengeli_plansiz_motorla_bit_bit_ayni()
    {
        var actual = Fingerprint();
        Assert.True(Expected == actual, $"parmak izi: {actual}");
    }

    internal static string Fingerprint()
    {
        var simulator = MatchEngine.CreateSimulator();
        var text = new StringBuilder();
        for (uint seed = 0; seed < MatchCount; seed++)
        {
            foreach (var input in (MatchInput[])[TestTeams.Match(seed), TestTeams.Even(seed), TestTeams.Stomp(seed), TestTeams.Split(seed)])
            {
                var result = simulator.Simulate(input);
                foreach (var e in result.Events)
                    text.Append(e.GetType().Name).Append('|').Append(e.T.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(e.Text).Append('\n');
                var end = result.End;
                text.Append(end.Minute).Append(end.Winner).Append(end.Kind)
                    // 9 hane: Math.Exp Windows ile Linux'ta son bitte farklı (CI ile yerel 17. hanede ayrışıyordu).
                    .Append(end.WinnerProbability.ToString("F9", CultureInfo.InvariantCulture)).Append('\n');
                foreach (var frame in result.GoldFrames)
                {
                    foreach (var c in frame.Champions)
                        text.Append(c.Gold).Append(',').Append(c.Cs).Append(';');
                    text.Append('\n');
                }
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
