using LolDraft.Engine.Events;

namespace LolDraft.Engine.Simulation;

/// <summary>
/// Baron'un zamanı (§8.63, kullanıcı fikri 2026-11-28: sabit dakika ya da karar anı yerine rastgele). Baron 20:00'de doğar;
/// alınana kadar her dakika iki yoldan biriyle alınabilir:
///   1. Baron etrafında savaş: dakika başında %30 ihtimalle o dakika iki takım çukura gider (objektif takvimine yazılır;
///      30. saniyede savaş, öncesinde objektif öncesi yakalama ihtimali). 25:30'a kadar kimse almadıysa savaş kesin.
///      Geç oyun kararının dakikası (25.) hariç.
///   2. Sayı üstünlüğü: savaş yazılmayan dakikanın 42. saniyesinde (o dakikanın yakalamaları 5-40. sn'de) bir takımın
///      ayakta kalanı rakibinden fazlaysa Baron'a o başlar; rakip eksik kadroyla gelir, savaş (sadece yaşayanlar
///      savaşır, sayı farkı ihtimalde: eşit altında 5'e 4 kabaca %60, 5'e 3 %70 üstü). Rakipsiz alma denendi: Baron'ların %4'ü,
///      ve rakibin kimin çukura gittiği olaylardan okunamıyordu (test yardımcıları); çıkarıldı.
/// Örnek: 21:12'de Kırmızı'nın Jinx'i yakalanır; 21:42'de Mavi beşe dört Baron'a başlar, Kırmızı gelir, savaşı Mavi
/// kazanır. Ya da 22. dakika başında zar tutar: 22:30'da iki takım Baron'da savaşır.
/// Maçta bir Baron (eskisi gibi; ortalama dakika eskisine yakın). Kuşatma Baron'un dakikasında yok.
/// </summary>
internal sealed partial class MatchRun
{
    private const int BaronSpawnMinute = 21;
    private const int BaronForcedMinute = 26;
    private const double BaronFightChance = 0.3;
    private const int BaronCheckSecond = 42;

    // Baron savaşa yazıldı ya da alındı (maçta bir kez).
    private bool _baronPlanned;

    // Sayı üstünlüğüyle başlanan Baron'un çağrıdan savaşa süresi (sn): 42 + 15 = 57, dakikanın içinde.
    private const double BaronOpeningLead = 15;

    // Sayı üstünlüğüyle Baron'a başlanan dakika (o dakika kuşatma yok); yoksa 0.
    private int _baronMinute;

    // Dakika başında: Baron savaşı bu dakikaya mı (takvime yazılır, ScheduleObjective'den önce çağrılır), yoksa sayı
    // üstünlüğü bakışı mı. Objektifli dakikada (ejder, Elder) Baron yok. Zar sırası: savaş zarı (Baron akışından).
    private void ScheduleBaron(int minute)
    {
        if (_baronPlanned || minute < BaronSpawnMinute || minute >= FinalMinute || _objectiveAt.ContainsKey(minute))
            return;

        // Geç oyun kararının dakikasında (24:30) savaş yazılmaz: savaş kararla aynı saniyeye düşer, eski düzenle oynanırdı.
        // O dakika sadece sayı üstünlüğü bakışı (42. sn, karardan sonra).
        if (minute != LateDecisionMinute && (minute >= BaronForcedMinute || BaronRng.NextDouble() < BaronFightChance))
        {
            _baronPlanned = true;
            _objectiveAt[minute] = Objective.Baron;
            return;
        }

        var t = (minute - 1) * 60 + BaronCheckSecond;
        At(t, () => PlayBaronOpening(minute, t));
    }

    // Sayı üstünlüğü bakışı. Zar yok; savaşın zarları objektif akışından (PlayObjective).
    private void PlayBaronOpening(int minute, double t)
    {
        var blue = AliveAt(TeamSide.Blue, t).Count;
        var red = AliveAt(TeamSide.Red, t).Count;
        if (blue == red || _baronPlanned || _siegeCalledMinute == minute)
            return;

        _baronPlanned = true;
        _baronMinute = minute;
        var starter = blue > red ? TeamSide.Blue : TeamSide.Red;
        // Konumlu simülasyon (§17.12): iki takım şimdi çağrılır, savaş 15 sn sonra (yetişen girer).
        var fightT = t + BaronOpeningLead;
        MusterObjective(minute, Objective.Baron, fightT, t);
        At(fightT, () => PlayObjective(minute, Objective.Baron, fightT, $"{starter.DisplayName()} sayı üstünlüğüyle Baron'a başladı"));
    }
}
