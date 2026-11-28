namespace LolDraft.Domain;

/// <summary>Turnuvanın beklenen hataları (§8.69). Kodlar istemciyle sözleşmedir, değiştirilmez.</summary>
public static class TournamentErrors
{
    public static readonly Error NotFound = new("tournament_not_found", "Turnuva bulunamadı.");
    public static readonly Error NotInTournament = new("not_in_tournament", "Bu turnuvada koltuğun yok.");
    public static readonly Error NoMatch = new("no_match", "Şu an oynayacağın bir maç yok.");
}
