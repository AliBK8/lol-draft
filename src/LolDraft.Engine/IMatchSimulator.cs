namespace LolDraft.Engine;

/// <summary>Motorun tek giriş kapısı. Aynı girdi her zaman aynı sonucu üretir.</summary>
public interface IMatchSimulator
{
    /// <summary>Maçı sonuna kadar oynar; cevabı verilmemiş karar anlarında planın varsayılanı (denge aracı, testler).</summary>
    MatchResult Simulate(MatchInput input);

    /// <summary>
    /// Etkileşimli (DESIGN.md §4.10 ②): ilk cevapsız karar anında durur. Cevap listeye eklenince maç baştan, aynı seed'le
    /// yeniden oynanır; karardan önceki olaylar birebir aynı kalır. Bütün kararlar cevaplıysa sonuç
    /// <see cref="Simulate"/> ile aynı.
    /// </summary>
    MatchProgress Play(MatchInput input);
}
