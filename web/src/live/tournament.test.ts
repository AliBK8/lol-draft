import { describe, expect, it } from 'vitest'
import type { Pairing, TournamentState } from '../api/types'
import { tournamentBracket } from './bracket'
import { activePairing, standing } from './tournament'

// Turnuva sayfasının kararları (§8.69).
const pairing = (seatA: number, seatB: number, extra: Partial<Pairing> = {}): Pairing => ({
  round: 'semifinal', seatA, seatB, format: 'bo1', opened: true, phase: 'waiting', winsA: 0, winsB: 0, winner: null,
  void: false, games: [], ...extra,
})

const state = (pairings: Pairing[], extra: Partial<TournamentState> = {}): TournamentState => ({
  code: 't', semifinal: 'bo1', final: 'bo3', fearless: false,
  seats: [0, 1, 2, 3].map((index) => ({ index, name: index === 0 ? 'Ali' : null })),
  pairings, champion: null, finished: false, ...extra,
})

describe('turnuva', () => {
  it('oyuncu yarı finalinde kalır, "turnuvaya dön" deyince finale geçer', () => {
    const semiDone = pairing(1, 2, { phase: 'finished', winner: 2, winsB: 1 })
    const s = state([semiDone, pairing(3, 0), pairing(2, 0, { round: 'final', format: 'bo3' })])
    // Final açık ama yarı finalden çıkmadı: son maçı izlesin.
    expect(activePairing(s, 2, [])).toBe(0)
    expect(activePairing(s, 2, [0])).toBe(2)
    // Kendi eşleşmesi açılmamışsa pano.
    expect(activePairing(state([pairing(1, 2, { opened: false })]), 1, [])).toBeNull()
  })

  it('panodaki durum: bekleniyor, finalde, elendi, şampiyon', () => {
    expect(standing(state([], { seats: [{ index: 0, name: null }] }), 0)).toContain('1 / 4')
    const semis = [pairing(1, 2, { winner: 2 }), pairing(3, 0)]
    expect(standing(state(semis), 2)).toContain('Finaldesin')
    expect(standing(state(semis), 1)).toContain('Elendin')
    expect(standing(state(semis, { finished: true, champion: 0 }), 3)).toBe('Şampiyon: Ali')
    expect(standing(state(semis, { finished: true, champion: 0 }), 0)).toBe('Turnuvayı kazandın!')
  })

  it('ağaç: kuradan önce boş yarı finaller, sonra kazananlar finale yazılır', () => {
    const [semis, final] = tournamentBracket(state([]), 0)
    expect(semis.matches).toHaveLength(2)
    expect(semis.matches[0].note).toBe('Kura bekleniyor')
    expect(final.matches[0].teams).toEqual([null, null])

    const rounds = tournamentBracket(state([pairing(1, 2, { winner: 2, phase: 'finished' }), pairing(3, 0, { phase: 'draft' })]), 0, 1)
    expect(rounds[0].matches[0].winner).toBe(1)
    expect(rounds[0].matches[1].note).toBe("Draft'ta")
    expect(rounds[0].matches[1].current).toBe(true)
    expect(rounds[0].matches[1].teams[1]?.name).toBe('Ali')
    // Final: 1. yarı finalin kazananı (Oyuncu 3) yazılı, diğeri belli değil.
    expect(rounds[1].matches[0].teams.map((t) => t?.name ?? null)).toEqual(['Oyuncu 3', null])
    expect(rounds[1].matches[0].need).toBe(2)
  })
})
