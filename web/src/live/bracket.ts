import type { LobbyState, Pairing, Seat, Side, TournamentState } from '../api/types'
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
  /** Kutunun altındaki kısa durum ("Draft'ta", "Maç oynanıyor"…); yoksa yazılmaz. */
  note?: string
  /** Oyuncunun içinde oynadığı eşleşme (lobi ekranı skorunu kendi görünür skoruyla değiştirir, §8.15). */
  current?: boolean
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

const NOTES: Record<Pairing['phase'], string> = {
  waiting: 'Hazırlık',
  draft: "Draft'ta",
  match: 'Maç oynanıyor',
  finished: 'Bitti',
}

/** Turnuva koltuğunun adı: takım adı, yoksa "Oyuncu N"; oyuncunun kendisi adsızsa "Sen". */
export function seatName(state: TournamentState, seat: number, you: number | null): string {
  const name = state.seats.find((s) => s.index === seat)?.name
  return name ?? (seat === you ? 'Sen' : `Oyuncu ${seat + 1}`)
}

/**
 * Turnuvanın ağacı (§8.69): [yarı finaller, final]. Kuradan önce iki boş yarı final; final, yarı finaller bitene kadar
 * kazananı belli olanlarla ("belli değil" yerine). <paramref name="current"/>: oyuncunun içinde oynadığı eşleşme.
 */
export function tournamentBracket(state: TournamentState, you: number | null, current: number | null = null): BracketRound[] {
  const team = (seat: number, wins: number): BracketTeam => ({
    name: seatName(state, seat, you),
    you: seat === you,
    side: null,
    wins,
  })
  const match = (p: Pairing, index: number): BracketMatch => ({
    teams: [team(p.seatA, p.winsA), team(p.seatB, p.winsB)],
    need: WINS_TO_TAKE[p.format],
    winner: p.winner === null ? null : p.winner === p.seatA ? 0 : 1,
    note: p.void ? 'Oynanmadı' : p.opened ? NOTES[p.phase] : 'Lobi açılıyor',
    current: index === current,
  })

  const semis = state.pairings.filter((p) => p.round === 'semifinal')
  const semiMatches: BracketMatch[] = semis.length
    ? semis.map((p) => match(p, state.pairings.indexOf(p)))
    : [0, 1].map(() => ({ teams: [null, null], need: WINS_TO_TAKE[state.semifinal], winner: null, note: 'Kura bekleniyor' }))

  const finalPairing = state.pairings.find((p) => p.round === 'final')
  const finalMatch: BracketMatch = finalPairing
    ? match(finalPairing, state.pairings.indexOf(finalPairing))
    : {
        teams: [0, 1].map((i) => (semis[i]?.winner != null ? team(semis[i].winner!, 0) : null)) as [BracketTeam | null, BracketTeam | null],
        need: WINS_TO_TAKE[state.final],
        winner: null,
        note: state.finished ? 'Oynanmadı' : undefined,
      }

  return [
    { title: 'Yarı final', matches: semiMatches },
    { title: 'Final', matches: [finalMatch] },
  ]
}
