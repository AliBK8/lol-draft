import type { ReactNode } from 'react'
import { bracketColumns, type BracketMatch, type BracketRound } from '../live/bracket'

// Turnuva ağacı (hazır ekranı, §8.68): sütunlar (sol yarı | final | sağ yarı), her sütunda maç kutuları. Kutuda iki
// takım: renk şeridi (bu maçtaki renk), ad, seri noktaları (dolu = galibiyet), galibiyet sayısı. Bugün tek kutu.
export function Bracket({ rounds, meta }: { rounds: BracketRound[]; meta?: ReactNode }) {
  const columns = bracketColumns(rounds)
  const sides = columns.length > 1
  return (
    <div className={sides ? 'bracket sides' : 'bracket'}>
      {columns.map((column, c) => (
        <div key={c} className={`bracket-col ${column.place}`}>
          <div className="bracket-title">
            <span className="eyebrow">{column.title}</span>
            {column.place === 'center' && meta}
          </div>
          <div className="bracket-matches">
            {column.matches.map((match, m) => (
              <MatchBox key={m} match={match} />
            ))}
          </div>
        </div>
      ))}
    </div>
  )
}

function MatchBox({ match }: { match: BracketMatch }) {
  return (
    <div className={match.current ? 'bracket-match current' : 'bracket-match'}>
      {match.teams.map((team, i) => {
        const result = match.winner === null ? '' : match.winner === i ? 'won' : 'lost'
        const classes = ['bracket-team', team?.side ?? '', team?.you ? 'you' : '', result, team ? '' : 'tbd']
        return (
          <div key={i} className={classes.filter(Boolean).join(' ')}>
            <span className="bracket-stripe" aria-hidden="true" />
            <span className="bracket-name">
              {team?.name ?? 'Belli değil'}
              {team?.you && team.name !== 'Sen' && <small> · Sen</small>}
            </span>
            <span className={`pips ${team?.side ?? ''}`} aria-label={team ? `${team.wins} / ${match.need} galibiyet` : undefined}>
              {Array.from({ length: match.need }, (_, k) => (
                <i key={k} className={team && k < team.wins ? 'on' : ''} />
              ))}
            </span>
            <b className="bracket-wins">{team ? team.wins : '–'}</b>
          </div>
        )
      })}
      {match.note && <small className="bracket-note">{match.note}</small>}
    </div>
  )
}
