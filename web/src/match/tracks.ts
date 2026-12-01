// Motorun izi (DESIGN.md §17.8): şampiyon haritada nerede. Ekran tahmin etmez; motorun söylediği adımı yürüme
// grafiğinin (data/map-graph.json, motorla ortak) kenar çizgisi üstünde çizer.
//
// Adım: [t0, t1, from, to, f0, f1]. t0'dan t1'e from-to kenarında f0 oranından f1 oranına yürür (0 from, 1 to);
// adımlar arasında son yerinde bekler. t0 = t1 ve from = to: ışınlanma (doğma, recall).
//
// Tek görsel ekleme: aynı düğümde bekleyenler üst üste binmesin diye düğümün etrafında diziliş (takım kendi üssüne
// doğru, yuvalar yan yana). Düğüm motordan; dizilişin kendisi sadece çizim. Yürüyüş hep kenarın çizgisinde; düğümde
// beklemeye başlayınca 1,5 sn'de düğümden dizilişteki yerine kayar, yola çıkmadan önce aynı yoldan döner. Diziliş yeri
// düğümü düz çizgiyle gören (arada duvar olmayan) noktalardan seçilir: kayma duvardan geçmez.
import type { Side } from '../api/types'
import graph from '../../../data/map-graph.json'
import { BASE, type Point } from './geometry'
import { walkable } from './nav'

/** [t0, t1, from, to, f0, f1] */
export type TrackStep = [number, number, string, string, number, number]

export interface Pose {
  point: Point
  dead: boolean
}

const lerp = (a: Point, b: Point, k: number): Point => [a[0] + (b[0] - a[0]) * k, a[1] + (b[1] - a[1]) * k]
const dist = (a: Point, b: Point) => Math.hypot(a[0] - b[0], a[1] - b[1])

const NODES = new Map<string, Point>(graph.nodes.map((n) => [n.id, [n.x, n.y] as Point]))

interface Line {
  points: Point[]
  /** Noktaların çizginin başından uzaklığı. */
  cum: number[]
}

const LINES = new Map<string, Line>()
for (const e of graph.edges) {
  const points = e.points as unknown as Point[]
  const line = (pts: Point[]): Line => {
    const cum = [0]
    for (let i = 1; i < pts.length; i++) cum.push(cum[i - 1] + Math.hypot(pts[i][0] - pts[i - 1][0], pts[i][1] - pts[i - 1][1]))
    return { points: pts, cum }
  }
  LINES.set(`${e.a}|${e.b}`, line(points))
  LINES.set(`${e.b}|${e.a}`, line([...points].reverse()))
}

/** Kenarın çizgisinde f oranındaki nokta (uzunluğa göre). */
function onEdge(from: string, to: string, f: number): Point {
  if (from === to) return NODES.get(from)!
  const line = LINES.get(`${from}|${to}`)
  if (!line) throw new Error(`grafikte kenar yok: ${from}-${to}`)
  const total = line.cum[line.cum.length - 1]
  const d = Math.max(0, Math.min(1, f)) * total
  let i = 1
  while (i < line.cum.length - 1 && line.cum[i] < d) i++
  const k = (d - line.cum[i - 1]) / (line.cum[i] - line.cum[i - 1] || 1)
  const [ax, ay] = line.points[i - 1]
  const [bx, by] = line.points[i]
  return [ax + (bx - ax) * k, ay + (by - ay) * k]
}

// --- Görsel diziliş: düğüm başına bir kez ---
const SLOT_GAP = 12
const SIDE_GAP = 16
const FORMATION_GAP = 22
const REACH = 70
const spots = new Map<string, Point[]>()

/** a'dan b'ye düz çizgi yürünebilir mi (2,5 birimde bir bakılır). */
function clearLine(a: Point, b: Point): boolean {
  const n = Math.ceil(Math.hypot(b[0] - a[0], b[1] - a[1]) / 2.5)
  for (let i = 1; i <= n; i++) if (!walkable(lerp(a, b, i / n))) return false
  return true
}

/** Duvara biraz uzak mı: 6 birim çevresi de yürünebilir (ikon duvara taşmasın). */
const roomy = ([x, y]: Point) => [[0, 0], [6, 0], [-6, 0], [0, 6], [0, -6]].every(([dx, dy]) => walkable([x + dx, y + dy]))

/**
 * Düğümde bekleyenin yeri: takım kendi üssüne doğru, yuvalar yan yana. Adaylar: düğüme REACH içinde, düğümü düz
 * çizgiyle gören, duvara yakın olmayan ızgara noktaları (5 birimde bir). Yuvalar sırayla (mavi 0-4, kırmızı 0-4)
 * istediği yere en yakın, öncekilerden en az FORMATION_GAP uzak adayı alır; yer kalmazsa aralık daralır.
 */
function spotOf(node: string, side: Side, slot: number): Point {
  let placed = spots.get(node)
  if (!placed) {
    const c = NODES.get(node)!
    const candidates: Point[] = []
    for (let y = Math.round(c[1] - REACH); y <= c[1] + REACH; y += 5)
      for (let x = Math.round(c[0] - REACH); x <= c[0] + REACH; x += 5) {
        const p: Point = [x, y]
        if (Math.hypot(x - c[0], y - c[1]) <= REACH && roomy(p) && clearLine(c, p)) candidates.push(p)
      }
    placed = []
    for (const sd of ['blue', 'red'] as const) {
      // Kendi üssüne doğru birim yön ve ona dik yön.
      const [bx, by] = BASE[sd]
      const len = Math.hypot(bx - c[0], by - c[1]) || 1
      const back: Point = [(bx - c[0]) / len, (by - c[1]) / len]
      const across: Point = [-back[1], back[0]]
      for (let s = 0; s < 5; s++) {
        const want: Point = [c[0] + back[0] * SIDE_GAP + across[0] * (s - 2) * SLOT_GAP, c[1] + back[1] * SIDE_GAP + across[1] * (s - 2) * SLOT_GAP]
        let best: Point | undefined
        for (let gap = FORMATION_GAP; !best && gap >= 8; gap -= 4) {
          let bestD = Infinity
          for (const p of candidates) {
            if (placed.some((q) => dist(p, q) < gap)) continue
            const d = dist(p, want)
            if (d < bestD) {
              bestD = d
              best = p
            }
          }
        }
        placed.push(best ?? c)
      }
    }
    spots.set(node, placed)
  }
  return placed[(side === 'blue' ? 0 : 5) + slot]
}

const RAMP = 1.5
const IDLE_SWAY = 3

/** t anında yer. `dead` timeline'dan (kill olayları) gelir: ölü öldüğü yerde silik durur, iz orada bekler. */
export function poseAt(steps: readonly TrackStep[], t: number, side: Side, slot: number, dead: boolean): Pose {
  // t0 ≤ t olan son adım (ikili arama).
  let lo = 0
  let hi = steps.length - 1
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1
    if (steps[mid][0] <= t) lo = mid
    else hi = mid - 1
  }
  const [t0, t1, from, to, f0, f1] = steps[lo]
  const next = steps[lo + 1]

  // Yürüyor: kenarın çizgisinde.
  if (t < t1 && t1 > t0) return { point: onEdge(from, to, f0 + ((f1 - f0) * (t - t0)) / (t1 - t0)), dead }

  // Bekliyor: kenar ortasındaysa (yolda öldüğü yer) orada. Düğümdeyse düğümden dizilişteki yerine kayar (varıştan
  // sonra RAMP sn), yola çıkmadan RAMP sn önce düğüme döner; arada hafif kıpırdanır. Ölü kıpırdamaz.
  const atNode = from === to || f1 >= 1 || f1 <= 0
  if (!atNode) return { point: onEdge(from, to, f1), dead }
  const node = from === to ? from : f1 >= 1 ? to : from
  const c = NODES.get(node)!
  const spot = spotOf(node, side, slot)
  const k = Math.max(0, Math.min(1, (t - t1) / RAMP, next ? (next[0] - t) / RAMP : 1))
  const p = lerp(c, spot, k)
  if (dead) return { point: p, dead }
  const sway = k * IDLE_SWAY
  const a = t * 0.35 + slot * 1.7 + (side === 'red' ? 0.9 : 0)
  const swayed: Point = [p[0] + Math.sin(a) * sway, p[1] + Math.sin(a * 1.53 + 1) * sway * 0.7]
  return { point: walkable(swayed) ? swayed : p, dead }
}
