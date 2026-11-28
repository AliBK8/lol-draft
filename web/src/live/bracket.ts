import type { LobbyState, Seat, Side } from '../api/types'
import type { VisibleScore } from './reveal'
import { WINS_TO_TAKE } from './series'

// Turnuva ağacı (hazır ekranı, §8.68): turlar → maç kutuları. Bugün lobi tek seri (1v1): tek tur, tek kutu (final).
// İleride 4 takımlı turnuva (rastgele eşleşme, iki yarı final, final) aynı modelle: [yarı finaller, final].

export interface BracketTeam {
  /** Ekrandaki ad: takım adı, yoksa "Sen" / "Rakip". */
  name: string
  you: boolean
  /** Bu maçta oynadığı renk (oynanmakta olan seride); seri bittiyse ya da maç yoksa null. */
  side: Side | null
  /** Görünür galibiyet (izlenmemiş maç sayılmaz, §8.15). */
  wins: number
}

export interface BracketMatch {
  /** Henüz belli olmayan takım (önceki turun kazananı) null. */
  teams: [BracketTeam | null, BracketTeam | null]
  /** Seriyi almak için gereken galibiyet (bo3 → 2). */
  need: number
  /** Kazanan takımın sırası (0 / 1); sürüyorsa null. */
  winner: 0 | 1 | null
}

export interface BracketRound {
  title: string
  matches: BracketMatch[]
}

/** Bugünkü lobinin ağacı: tek tur, tek maç (final). A koltuğu üstte. */
export function seriesBracket(lobby: LobbyState, you: Seat, score: VisibleScore): BracketRound[] {
  const team = (seat: Seat): BracketTeam | null => {
    const state = lobby.seats.find((s) => s.seat === seat)
    if (!state) return null
    return {
      name: state.name ?? (seat === you ? 'Sen' : 'Rakip'),
      you: seat === you,
      side: score.winner ? null : lobby.blueTeam === seat ? 'blue' : 'red',
      wins: seat === 'A' ? score.winsA : score.winsB,
    }
  }
  const winner = score.winner === 'A' ? 0 : score.winner === 'B' ? 1 : null
  return [{ title: 'Final', matches: [{ teams: [team('A'), team('B')], need: WINS_TO_TAKE[lobby.format], winner }] }]
}

export interface BracketColumn {
  title: string
  matches: BracketMatch[]
  /** Ağacın hangi yanında: sol yarı, orta (final), sağ yarı. Çizgiler ortaya doğru. */
  place: 'left' | 'center' | 'right'
}

/**
 * Ekran sütunları: son tur (final) ortada; önceki her turun maçlarının ilk yarısı solda, ikinci yarısı sağda (sağ
 * yan aynalı: ilk tur en dışta). Örnek 4 takım: [Yarı final 1] [Final] [Yarı final 2].
 */
export function bracketColumns(rounds: BracketRound[]): BracketColumn[] {
  const final = rounds.at(-1)
  if (!final) return []
  const early = rounds.slice(0, -1)
  const half = (r: BracketRound) => Math.ceil(r.matches.length / 2)
  const left = early.map((r) => ({ title: r.title, matches: r.matches.slice(0, half(r)), place: 'left' as const }))
  const right = early
    .map((r) => ({ title: r.title, matches: r.matches.slice(half(r)), place: 'right' as const }))
    .reverse()
  return [...left, { title: final.title, matches: final.matches, place: 'center' }, ...right]
}
