using System.Collections.Concurrent;
using LolDraft.Application;
using LolDraft.Domain;

namespace LolDraft.Infrastructure.Lobbies;

/// <summary>Açık turnuvalar bellekte (§8.69), <see cref="InMemoryLobbyRepository"/> ile aynı kurallar.</summary>
internal sealed class InMemoryTournamentRepository : ITournamentRepository
{
    private readonly ConcurrentDictionary<LobbyCode, Tournament> _tournaments = new();
    private readonly ConcurrentDictionary<LobbyCode, string> _owners = new();
    private readonly Lock _addLock = new();

    public Task<LobbyAddResult> TryAdd(Tournament tournament, string owner, int maxPerOwner, int maxTotal, CancellationToken ct)
    {
        lock (_addLock)
        {
            if (_tournaments.Count >= maxTotal)
                return Task.FromResult(LobbyAddResult.ServerFull);
            if (_owners.Values.Count(o => o == owner) >= maxPerOwner)
                return Task.FromResult(LobbyAddResult.OwnerLimitReached);
            if (!_tournaments.TryAdd(tournament.Code, tournament))
                throw new InvalidOperationException("Turnuva kodu çakıştı.");

            _owners[tournament.Code] = owner;
            return Task.FromResult(LobbyAddResult.Added);
        }
    }

    public void Remove(LobbyCode code)
    {
        _tournaments.TryRemove(code, out _);
        _owners.TryRemove(code, out _);
    }

    public IReadOnlyCollection<LobbyCode> Codes() => [.. _tournaments.Keys];

    public Task<Result<T>> Execute<T>(LobbyCode code, Func<Tournament, Result<T>> action, CancellationToken ct)
    {
        if (!_tournaments.TryGetValue(code, out var tournament))
            return Task.FromResult(Result<T>.Fail(TournamentErrors.NotFound));

        lock (tournament)
        {
            if (!_tournaments.ContainsKey(code))
                return Task.FromResult(Result<T>.Fail(TournamentErrors.NotFound));

            return Task.FromResult(action(tournament));
        }
    }
}
