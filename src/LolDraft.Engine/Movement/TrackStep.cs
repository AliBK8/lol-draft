namespace LolDraft.Engine.Movement;

/// <summary>
/// Şampiyonun izinin bir adımı (DESIGN.md §17.4, §17.8): <see cref="T0"/>'dan <see cref="T1"/>'e grafiğin
/// <see cref="From"/>-<see cref="To"/> kenarında, kenarın <see cref="F0"/> oranından <see cref="F1"/> oranına yürür
/// (0 = From düğümü, 1 = To düğümü). Adımlar arasında son yerinde bekler.
/// Işınlanma (doğma, recall): <see cref="T0"/> = <see cref="T1"/>, From = To (düğüm), oranlar 0.
/// Örnek: ("blue-bot-0" → "river-bot", 0 → 1, 312 → 319,5): bot dış kuleden bot nehrine 7,5 sn yürüyüş.
/// Yarıda dönen: ("river-bot" → "pit-dragon", 0 → 0,4) ve ardından ("pit-dragon" → "river-bot", 0,6 → 1).
/// </summary>
public sealed record TrackStep(double T0, double T1, string From, string To, double F0, double F1);
