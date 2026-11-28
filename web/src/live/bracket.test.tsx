import { renderToString } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { LobbyState } from '../api/types'
import { Bracket } from '../screens/Bracket'
import { bracketColumns, seriesBracket, type BracketRound } from './bracket'
import { visibleScore } from './reveal'

// Hazır ekranının turnuva ağacı (§8.68).
const lobby = (extra: Partial<LobbyState> = {}): LobbyState => ({
  code: 'x', revision: 1, format: 'bo3', fearless: false, isFull: true, gameNumber: 2, blueTeam: 'B',
  winsA: 1, winsB: 0, winner: null, endReason: null, ready: [], draft: null, live: null, serverNow: '',
  seats: [
    { seat: 'A', connected: true, absentSince: null, name: 'Ejderler' },
    { seat: 'B', connected: true, absentSince: null, name: null },
  ],
  games: [{ number: 1, match: 'm1', blue: 'A', winner: 'A' }],
  ...extra,
})

describe('turnuva ağacı', () => {
  it('bugünkü seri tek tur, tek final kutusu; izlenmemiş maç sayılmaz', () => {
    const l = lobby()
    const [final] = seriesBracket(l, 'B', visibleScore(l, 0))
    expect(final.title).toBe('Final')
    const [a, b] = final.matches[0].teams
    expect(a).toEqual({ name: 'Ejderler', you: false, side: 'red', wins: 0 })
    expect(b).toEqual({ name: 'Sen', you: true, side: 'blue', wins: 0 })
    expect(final.matches[0].need).toBe(2)

    const seen = seriesBracket(l, 'B', visibleScore(l, 1))[0].matches[0]
    expect(seen.teams[0]?.wins).toBe(1)
    expect(seen.winner).toBeNull()
  })

  it('seri bitince kazanan işaretli, renk yok', () => {
    const l = lobby({ winner: 'A', endReason: 'played', winsA: 2, games: [
      { number: 1, match: 'm1', blue: 'A', winner: 'A' },
      { number: 2, match: 'm2', blue: 'B', winner: 'A' },
    ] })
    const match = seriesBracket(l, 'B', visibleScore(l, 2))[0].matches[0]
    expect(match.winner).toBe(0)
    expect(match.teams.map((t) => t?.side)).toEqual([null, null])
  })

  it('4 takım: yarı finaller iki yanda, final ortada', () => {
    const team = (name: string) => ({ name, you: false, side: null, wins: 0 })
    const rounds: BracketRound[] = [
      { title: 'Yarı final', matches: [
        { teams: [team('A'), team('B')], need: 2, winner: null },
        { teams: [team('C'), team('D')], need: 2, winner: null },
      ] },
      { title: 'Final', matches: [{ teams: [null, null], need: 3, winner: null }] },
    ]
    const columns = bracketColumns(rounds)
    expect(columns.map((c) => [c.place, c.matches.length])).toEqual([['left', 1], ['center', 1], ['right', 1]])
    expect(columns[2].matches[0].teams[0]?.name).toBe('C')

    const html = renderToString(<Bracket rounds={rounds} />)
    expect(html.match(/class="bracket-match"/g)).toHaveLength(3)
    expect(html).toContain('Belli değil')
    expect(html).toContain('bracket sides')
  })
})
