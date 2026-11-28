import type { TournamentState } from '../api/types'
import { seatName } from './bracket'

// Turnuva sayfasının kararları (§8.69): oyuncu hangi eşleşmenin lobisinde olmalı, panoda ne yazar.

/**
 * Oyuncunun girmesi gereken eşleşme: içinde olduğu, lobisi açık, "turnuvaya dön" demediği ilk eşleşme (yarı final
 * finalden önce: son maçını izlemeden finale çekilmez). Yoksa null (turnuva panosu).
 */
export function activePairing(state: TournamentState, seat: number, left: number[]): number | null {
  const index = state.pairings.findIndex(
    (p, i) => (p.seatA === seat || p.seatB === seat) && p.opened && !p.void && !left.includes(i),
  )
  return index < 0 ? null : index
}

/** Panodaki durum satırı: oyuncunun turnuvadaki yeri. */
export function standing(state: TournamentState, seat: number | null): string {
  const full = state.seats.length === 4
  if (!full) return `Oyuncular bekleniyor · ${state.seats.length} / 4. Dördüncü kişi girince kura çekilir.`
  if (state.finished) {
    if (state.champion === null) return 'Turnuva bitti; şampiyon çıkmadı.'
    return state.champion === seat ? 'Turnuvayı kazandın!' : `Şampiyon: ${seatName(state, state.champion, seat)}`
  }
  if (seat === null) return 'Turnuvayı izliyorsun.'
  const mine = state.pairings.filter((p) => p.seatA === seat || p.seatB === seat)
  if (mine.some((p) => (p.winner !== null && p.winner !== seat) || p.void)) return 'Elendin. Turnuvayı buradan izleyebilirsin.'
  const final = state.pairings.find((p) => p.round === 'final')
  if (!final && mine.some((p) => p.winner === seat)) return 'Finaldesin! Diğer yarı final bitince final başlar.'
  return 'Maçın hazırlanıyor…'
}
