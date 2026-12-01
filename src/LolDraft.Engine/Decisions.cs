using LolDraft.Engine.Events;

namespace LolDraft.Engine;

/// <summary>Maç içi karar anının türü (DESIGN.md §4.10 ②). F2: ejder; F3: geç oyun; §8.64: savaş sonrası ve ace.</summary>
public enum DecisionKind
{
    /// <summary>14. dakikadan sonraki ejder ve Elder: savaş mı, takas mı.</summary>
    Dragon,

    /// <summary>24:30'da bir kez: split mi, grup mu (harita düzeni 3 dakika).</summary>
    LateGame,

    /// <summary>Kazanılan objektif savaşından sonra (tek taraflı, kazanan seçer): kaçanları kovala mı, kuleye mi dön.</summary>
    Chase,

    /// <summary>
    /// Ace'den sonra (rakibin en fazla 1'i ayakta), kapıya dayanmışken (tek taraflı, savaşı kazanan seçer): bitirmeye mi
    /// git, reset mi.
    /// </summary>
    Ace,
}

/// <summary>Bir karar anında takımın seçeneği. Her tür kendi alt kümesini kabul eder (<see cref="Decisions.Options"/>).</summary>
public enum DecisionOption
{
    /// <summary>Ejder: çukura git, savaş.</summary>
    Fight,

    /// <summary>Ejder: çukuru bırak, karşı yan koridorda kule al.</summary>
    Trade,

    /// <summary>Geç oyun: splitçi yan koridorda, dört kişi grup (1-4).</summary>
    Split,

    /// <summary>Geç oyun: beş kişi tek koridorda (Grup).</summary>
    Group,

    /// <summary>Savaş sonrası: kaçanları ormana kadar kovala.</summary>
    Chase,

    /// <summary>Savaş sonrası: yakındaki kuleye dön.</summary>
    Push,

    /// <summary>Ace: hemen bitirmeye git (dirilenlerle kuşatma).</summary>
    Finish,

    /// <summary>Ace: güvenli kuleyi al, geri çekil.</summary>
    Reset,
}

/// <summary>Bir karar anında iki takımın seçimi (karar sırasıyla <see cref="MatchInput.Decisions"/> listesinde).</summary>
public sealed record DecisionAnswer(DecisionOption Blue, DecisionOption Red);

/// <summary>
/// Cevap bekleyen karar anı (DESIGN.md §4.10 ②): <see cref="IMatchSimulator.Play"/> burada durur. Seçmeyen takım planının
/// varsayılanını oynar (<paramref name="BlueDefault"/>, <paramref name="RedDefault"/>).
/// </summary>
/// <param name="Index">Kararın sırası (0'dan); cevabı <see cref="MatchInput.Decisions"/>'ın bu indeksine gelir.</param>
/// <param name="T">Karar anı (oyun saniyesi): oynatma burada durur. Bu andan önceki olaylar cevaptan bağımsızdır.</param>
/// <param name="FightT">Kararın sonucu (savaş ya da takas) bu saniyede; arada şampiyonlar yürür. Geç oyunda karar anı.</param>
/// <param name="Objective">Objektif kararıysa objektif; geç oyun kararında boş.</param>
/// <param name="Decider">
/// Tek taraflı kararda seçen takım (savaş sonrası ve ace: savaşı kazanan); diğer takımın cevabı varsayılanı, motor ona
/// bakmaz. İki taraflı kararda boş.
/// </param>
public sealed record DecisionPoint(
    int Index, DecisionKind Kind, double T, double FightT, Objective? Objective, DecisionOption BlueDefault,
    DecisionOption RedDefault, TeamSide? Decider = null);

/// <summary>
/// Etkileşimli simülasyonun sonucu: maç bittiyse <see cref="Result"/>; bir karar cevap bekliyorsa <see cref="Pending"/> ve
/// o ana kadarki (<see cref="DecisionPoint.T"/>'den önceki) olaylar ile dakika kareleri.
/// </summary>
public sealed record MatchProgress(
    MatchResult? Result, DecisionPoint? Pending, IReadOnlyList<MatchEvent> Events, IReadOnlyList<GoldFrame> GoldFrames)
{
    public bool IsFinished => Result is not null;

    /// <summary>Şampiyonların izi (DESIGN.md §17): biten maçta Nexus'a, beklemede karar anına kadar.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Movement.TrackStep>> Tracks { get; init; } =
        new Dictionary<string, IReadOnlyList<Movement.TrackStep>>();
}

/// <summary>Karar türlerinin kuralları: hangi seçenekler geçerli.</summary>
public static class Decisions
{
    private static readonly DecisionOption[] ObjectiveOptions = [DecisionOption.Fight, DecisionOption.Trade];
    private static readonly DecisionOption[] LateGameOptions = [DecisionOption.Split, DecisionOption.Group];
    private static readonly DecisionOption[] ChaseOptions = [DecisionOption.Chase, DecisionOption.Push];
    private static readonly DecisionOption[] AceOptions = [DecisionOption.Finish, DecisionOption.Reset];

    public static IReadOnlyList<DecisionOption> Options(DecisionKind kind) => kind switch
    {
        DecisionKind.Dragon => ObjectiveOptions,
        DecisionKind.LateGame => LateGameOptions,
        DecisionKind.Chase => ChaseOptions,
        DecisionKind.Ace => AceOptions,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Bilinmeyen karar türü."),
    };

    /// <summary>Kararı tek takım mı verir (savaş sonrası, ace: savaşı kazanan); diğeri bekler.</summary>
    public static bool IsOneSided(DecisionKind kind) => kind is DecisionKind.Chase or DecisionKind.Ace;

    public static bool IsValid(DecisionKind kind, DecisionOption option) => Options(kind).Contains(option);
}
