// Maçın dondurulmuş belgesi (DESIGN.md §4.9, §8.15, §8.16): MatchReady ve GET /api/matches/{id} aynı biçim.
// Sunucudaki Application/Matches/MatchReplay.cs ile birebir; sözleşme kırılırsa `version` artar.
import type { PlanFit, PlanId, Role, Seat, Side } from '../api/types'
import type { TrackStep } from './tracks'

export type Lane = 'top' | 'mid' | 'bot'
export type River = 'top' | 'bottom'
export type ObjectiveKind = 'dragon' | 'herald' | 'baron' | 'elder' | 'finalFight'
/** İstilada çalınabilen kamplar (motorda JungleCamp). */
export type InvadeCamp = 'raptors' | 'wolves' | 'krugs'
/** Harita düzeni (motorda MapLayout, DESIGN.md §4.11). */
export type MapLayout = 'lanes' | 'group' | 'oneFour' | 'oneThreeOne'
/** Karar anının türü ve seçenekleri (DESIGN.md §4.10 ②). */
export type DecisionKind = 'dragon' | 'lateGame' | 'chase' | 'ace'
export type DecisionOption = 'fight' | 'trade' | 'split' | 'group' | 'chase' | 'push' | 'finish' | 'reset'

interface Base {
  /** Oyun saniyesi. */
  t: number
  /** Boşsa log'a yazılmaz, sadece haritayı yönlendirir. */
  text: string
}

export type MatchEvent =
  | (Base & { type: 'kill'; side: Side; killer: string; victim: string; until: number; lane: Lane | null; bounty: number })
  | (Base & { type: 'tower'; side: Side; lane: Lane; tier: 0 | 1 | 2 })
  | (Base & { type: 'plate' | 'cs' | 'surprise' | 'gankfail'; side: Side; lane: Lane })
  | (Base & { type: 'move'; participants: string[]; lane: Lane | null; river: River | null; lead: number; tail: number })
  | (Base & { type: 'skirmish'; side: Side; probability: number; river: River; blueCount: number; redCount: number })
  /** contested: savaşla mı alındı (ejder kararında rakip takasa gittiyse false: çukurda sadece alan takım); eski kayıtlarda yok. */
  | (Base & { type: 'objective'; objective: ObjectiveKind; side: Side; probability: number; contested?: boolean })
  /** Karar anı (DESIGN.md §4.10 ②): iki takımın seçimi; sonucu bir dakika sonra. */
  /** objective: objektif kararıysa (ejder, Elder); geç oyun kararında null. */
  | (Base & { type: 'decision'; index: number; kind: DecisionKind; objective: ObjectiveKind | null; blue: DecisionOption; red: DecisionOption })
  | (Base & {
      type: 'invade'
      /** İstila eden takım. */
      side: Side
      camp: InvadeCamp
      invaders: string[]
      /** Cevap verenler; boşsa kimse gelmedi. */
      defenders: string[]
      /** İstilacılar kampı aldı mı (cevapsız ya da çatışmayı kazandı). */
      stolen: boolean
      /** Çatışma olduysa istilacıların kazanma ihtimali. */
      probability: number | null
      lead: number
      tail: number
    })
  /** lane: kuşatmanın girdiği koridor (§4.11); eski kayıtlarda yok, Nexus'a yürüyüşte null. */
  | (Base & { type: 'siege'; side: Side; lead: number; tail: number; lane?: Lane | null })
  | (Base & {
      /** Harita düzeni (DESIGN.md §4.11), görünmez: takımın kimin hangi koridorda durduğu. Eski kayıtlarda yok. */
      type: 'layout'
      side: Side
      layout: MapLayout
      /** Yuva sırasıyla (top, jungle, mid, bot, support) koridor; null = ormanında. */
      posts: (Lane | null)[]
    })
  | (Base & { type: 'split'; side: Side; lane: Lane; splitter: string; answerer: string | null })
  | (Base & {
      /** Yakalanma (DESIGN.md §4.11 D): yer koridor (lane) ya da bir takımın ormanında kamp (jungle + camp). */
      type: 'catch'
      /** Avcıların takımı. */
      side: Side
      victim: string
      hunters: string[]
      /** Kurbanın yardıma gelen takım arkadaşları; boşsa düz yakalanma (log satırı kill'in kendisi). */
      helpers: string[]
      lane: Lane | null
      jungle: Side | null
      camp: InvadeCamp | null
      probability: number | null
      lead: number
      tail: number
    })
  /** Arkadan kapatma (§4.11 D), görünmez: objektif savaşına çukurun öbür ucundan geç gelenler. */
  | (Base & { type: 'flank'; side: Side; objective: ObjectiveKind; flankers: string[] })
  | (Base & { type: 'dragonSoul'; side: Side })
  | (Base & { type: 'throw'; side: Side; probability: number })
  | (Base & { type: 'nexus'; side: Side; probability: number | null })

export interface ChampionGold {
  champion: string
  side: Side
  gold: number
  cs: number
}

/** Dakika karesi: 10 şampiyon, her takım yuva sırasıyla (top, jungle, mid, bot, support). */
export interface GoldFrame {
  minute: number
  champions: ChampionGold[]
}

export interface RuleLine {
  rule: string
  side: Side
  context: string
  champion: string
  count: number
  impact: number
  text: string
}

export interface CarryLine {
  champion: string
  side: Side
  minute: number
  potentialShare: number
  text: string
}

export interface TeamGold {
  passive: number
  farm: number
  supportItem: number
  kill: number
  bounty: number
  assist: number
  plate: number
  tower: number
  objective: number
  total: number
}

export interface OffRoleLine {
  champion: string
  side: Side
  role: Role
  penalty: number
  goldDiff: number
  text: string
}

export interface Replay {
  version: number
  id: string
  gameNumber: number
  /** Bu maçta mavi olan koltuk. */
  blueTeam: Seat
  end: { minute: number; winner: Side; kind: 'siege' | 'finalFight'; winnerProbability: number }
  events: MatchEvent[]
  goldFrames: GoldFrame[]
  report: { rules: RuleLine[]; carries: CarryLine[]; blue: TeamGold; red: TeamGold; offRoles: OffRoleLine[] }
  /** İki takımın oyun planı ve draft'a uyumu (DESIGN.md §4.10). 2026-11-24'ten önceki kayıtlarda yok. */
  plans?: Record<Side, { plan: PlanId; fit: PlanFit }>
  /** Şampiyonların izi (DESIGN.md §17.8, sürüm 2): şampiyon → adımlar (tracks.ts). Sürüm 1'de yok: sadece karne. */
  tracks?: Record<string, TrackStep[]>
}

/**
 * Oynanmakta olan maçın karar anına kadarki belgesi (hub'ın MatchProgress olayı, DESIGN.md §4.10 ②). Sonuç, karne ve planlar
 * yok (maç sürüyor; rakibin planı maç sonunda). Olayların hepsi decision.t'den önce: oynatma orada durur.
 */
export interface LiveReplay {
  version: number
  gameNumber: number
  blueTeam: Seat
  events: MatchEvent[]
  goldFrames: GoldFrame[]
  decision: DecisionPrompt
  /** Karar anına kadarki iz (DESIGN.md §17.8). */
  tracks: Record<string, TrackStep[]>
}

export interface DecisionPrompt {
  index: number
  kind: DecisionKind
  /** Karar anı (oyun saniyesi). */
  t: number
  /** Kararın sonucu (savaş ya da takas) bu saniyede; geç oyunda karar anı. */
  fightT: number
  /** Objektif kararıysa objektif; geç oyun kararında null. */
  objective: ObjectiveKind | null
  options: DecisionOption[]
  /** Tek taraflı kararda (savaş sonrası, ace; §8.64) seçen takım; iki taraflıda null. */
  decider: Side | null
}

/** Oynatıcının çizdiği belge: bitmiş maç (Replay) ya da karar anına kadarki kısmı (LiveReplay). */
export type Tape = Pick<Replay, 'events' | 'goldFrames'> & { end?: Replay['end'] }

/**
 * Olayın rengi (log kartı, bant, harita işareti): olayı kazanan taraf. Çoğu olayda `side`; püskürtülen istilada
 * savunan (`side` istila eden).
 */
export function winnerSide(e: MatchEvent): Side | null {
  if (!('side' in e)) return null
  if (e.type === 'invade' && !e.stolen) return e.side === 'blue' ? 'red' : 'blue'
  return e.side
}
