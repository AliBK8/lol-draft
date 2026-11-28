// Sunucuyla JSON sözleşmesi (DESIGN.md §8.7, §8.12). Sunucudaki DTO'larla birebir; ad değişirse ikisi birlikte değişir.

export type Seat = 'A' | 'B'
export type Side = 'blue' | 'red'
export type Format = 'bo1' | 'bo3' | 'bo5'
export type Role = 'top' | 'jungle' | 'mid' | 'bot' | 'support'

export const ROLES: readonly Role[] = ['top', 'jungle', 'mid', 'bot', 'support']

/** POST /api/lobbies, /join ve /rejoin cevabı: koltuk + misafir token'ı (2 saat) + koltuk anahtarı (tek kullanımlık). */
export interface Ticket {
  code: string
  seat: Seat
  token: string
  rejoinToken: string
}

/** GET /api/champions: istemcinin bildiği her şey (gizli motor sayıları yok, §0). */
export interface Champion {
  id: string
  name: string
  roles: Role[]
  /** Yuva → rol dışı ceza (0 = kendi rolü; §16.8). */
  offRole: Record<Role, number>
}

export type DraftPhase = 'ban1' | 'pick1' | 'ban2' | 'pick2' | 'swap' | 'plan' | 'completed'

/** Oyun planı (DESIGN.md §4.10). */
export type PlanId = 'balanced' | 'dragonLate' | 'earlyPressure' | 'botPressure' | 'split' | 'fastFinish' | 'invade'

/** Planın draft'a uyumu (motordan): uyumlu kazanç ×1,25 ve bedel ×0,75, uymayan tersi. */
export type PlanFit = 'good' | 'neutral' | 'poor'

export interface DraftAction {
  step: number
  side: Side
  kind: 'ban' | 'pick'
  /** Zaman aşımındaki ban boş geçebilir. */
  champion: string | null
  byTimeout: boolean
}

export interface DraftState {
  phase: DraftPhase
  turn: Side | null
  step: 'ban' | 'pick' | null
  /** Bu adımın bitiş anı (sunucu saati); kalan = deadline − serverNow. */
  deadline: string | null
  actions: DraftAction[]
  /** Swap'ta yuva sırası: top, jungle, mid, bot, support. */
  blueLineup: string[] | null
  redLineup: string[] | null
  blueLocked: boolean
  redLocked: boolean
  fearlessLocks: string[]
  /** Plan fazı: takım seçti mi (hangi plan olduğu gizli, maç sonunda replay'de). */
  bluePlanChosen: boolean
  redPlanChosen: boolean
  /** Plan fazında takımın her plana uyumu; başka fazda null. */
  bluePlanFits: Partial<Record<PlanId, PlanFit>> | null
  redPlanFits: Partial<Record<PlanId, PlanFit>> | null
}

/** Rakibin ön izlemesi (§8.32, hub'dan OpponentPreview): side takımı step. adımda champion'u gösteriyor (null: bıraktı). */
export interface DraftPreview {
  side: Side
  step: number
  champion: string | null
}

export interface SeatState {
  seat: Seat
  connected: boolean
  /** Bağlı değilse ne zamandan beri (hükmen = absentSince + 2 dk). */
  absentSince: string | null
  /** Oyuncunun girerken verdiği takım adı (sunucuda doğrulanmış); vermediyse null. */
  name: string | null
}

export interface Game {
  number: number
  /** O maçta mavi olan koltuk. */
  blue: Seat
  winner: Seat
  /** Tekrar izleme kimliği (GET /api/matches/{match}). */
  match: string
}

/** Lobi durumu: GET /api/lobbies/{code} ve hub'ın LobbyUpdated olayı aynı biçim. */
export interface LobbyState {
  code: string
  /** Her değişimde artar; elindekinden küçük ya da eşitse at (§8.12). */
  revision: number
  format: Format
  fearless: boolean
  isFull: boolean
  gameNumber: number
  blueTeam: Seat
  winsA: number
  winsB: number
  winner: Seat | null
  endReason: 'played' | 'forfeit' | null
  ready: Seat[]
  seats: SeatState[]
  draft: DraftState | null
  games: Game[]
  /** Oynanmakta olan maç (DESIGN.md §4.10 ②); maç yoksa null. Maç sürerken draft null. */
  live: LiveState | null
  serverNow: string
}

/** Oynanan maç: karar bekliyorsa kararın durumu (hangi seçenek seçildiği gizli, sadece kim seçti). */
export interface LiveState {
  gameNumber: number
  decision: {
    index: number
    kind: 'dragon' | 'lateGame' | 'chase' | 'ace'
    /** Oynatmanın durduğu oyun saniyesi. */
    t: number
    /** Seçimin son anı (sunucu saati); kalan = deadline − serverNow. */
    deadline: string
    blueChosen: boolean
    redChosen: boolean
  } | null
}

export interface LobbyResponse {
  yourSeat: Seat
  lobby: LobbyState
}

/** Hata gövdesi (her uç noktada aynı, §8.7). */
export interface ApiErrorBody {
  error: string
  message: string
}

/** Turnuva bileti (§8.69): POST /api/tournaments ve /join cevabı. Anahtar maça girmek ve geri dönmek için (tek gizli). */
export interface TournamentTicket {
  code: string
  /** Turnuva koltuğu, 0-3 (açan 0). */
  seat: number
  key: string
}

export type PairingPhase = 'waiting' | 'draft' | 'match' | 'finished'

/** Eşleşme: lobide seatA = A koltuğu, seatB = B. Galibiyetler sunucuda yazılan (izlenmemiş maç da sayılır). */
export interface Pairing {
  round: 'semifinal' | 'final'
  seatA: number
  seatB: number
  format: Format
  /** Lobisi açıldı: oyuncular maçına girebilir. */
  opened: boolean
  phase: PairingPhase
  winsA: number
  winsB: number
  /** Kazanan turnuva koltuğu. */
  winner: number | null
  /** Lobisi kazanansız kapandı: kimse tur atlamadı. */
  void: boolean
  /** Oynanan maçların kimlikleri (/m/{id}). */
  games: string[]
}

/** GET /api/tournaments/{code}: herkese aynı görüntü. */
export interface TournamentState {
  code: string
  semifinal: Format
  final: Format
  fearless: boolean
  seats: { index: number; name: string | null }[]
  /** Kuradan sonra iki yarı final, ikisi bitince final. */
  pairings: Pairing[]
  champion: number | null
  finished: boolean
}
