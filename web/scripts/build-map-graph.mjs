// Yürüme grafiği (DESIGN.md §17.3, KONUM.md): haritanın düğümleri ve aralarındaki yürüme süreleri → data/map-graph.json.
// Motor süreyi okur (kim nereye kaç sn'de varır), ekran kenarın çizgisini çizer. İkisi aynı dosyadan: ayrı dünya yok.
//
// Nasıl kurulur (kavram):
// 1. Düğümler geometry.ts'ten: üsler, kuleler (3 koridor × 2 taraf × 3 kademe), koridor ortaları, 12 kamp, 2 nehir
//    noktası, 2 çukur. Duvara düşen nokta yürünebilir en yakın yere oturur.
// 2. Her düğümden yürünebilir ızgarada (navgrid.json, 5 birimlik hücre) yol aranır. Adım bedeli uzunluk ×
//    (1 + 1 / duvara uzaklık): yol duvar dibinden değil ortadan gider (ekrandaki eski A* 2 kullanıyordu; 2 yolu
//    dar orman geçitlerinden kaçırıp koridorlara itiyordu, teşhis §17.2).
// 3. Kenar: a'dan b'ye en iyi yol başka bir düğümün yanından (NEAR birim) geçmiyorsa a-b komşudur. Geçiyorsa yol
//    o düğümden geçen iki kenarın toplamıdır, ayrı kenar gerekmez. Böylece grafik küçük kalır, yollar doğal olur.
// 4. Kenarın süresi: çizginin uzunluğu / yürüme hızı (~345 oyun birimi/sn). Çizgi gereksiz köşelerinden ayıklanır.
// 5. Üs bölgesi: bir tarafın üssünden geçen kenar `base` ile işaretlenir. Rakip bu kenarı geçiş yolu olarak
//    kullanamaz (sadece üsse giden kuşatma); motorun yol aramasının kuralı (§17.3).
// 6. Kule menzili: kenarın çizgisi, uçlarında olmayan bir kuleye menzilden (750 oyun birimi ≈ 30 harita birimi) yakın
//    geçiyorsa o kule `towers`'a yazılır. Motor, kule ayaktayken rakip için bu kenarı kapatır (§17.3 kule kuralı).
//    Örnek: bot-center → red-mid-f1 kırmızı mid dış kulesinin 25 birim yanından geçer: kule ayaktayken mavi kullanamaz.
//
// Kullanım: npm run mapgraph   (görsel ya da geometri değişince; çıktı repoda)
import { readFileSync, writeFileSync } from 'node:fs'
import { BASE, JUNGLE, CAMP_KINDS, PIT, RIVER_SPOT, TOWERS, TOWER_S, pathPoint, WALK_SPEED } from '../src/match/geometry.ts'

const grid = JSON.parse(readFileSync(new URL('../src/match/navgrid.json', import.meta.url), 'utf8'))
const TARGET = new URL('../../data/map-graph.json', import.meta.url)
const N = grid.size
const CELL = grid.cell
/** Yol bu kadar yakınından geçiyorsa (harita birimi) aradaki düğüm sayılır. */
const NEAR = 14
/** Üs bölgeleri (harita birimi, dikdörtgen): görseldeki üs karesi. Mid üs kulesi içeride, top ve bot üs kulesi kapıda. */
const BASE_REGION = { blue: [0, 435, 165, 600], red: [435, 0, 600, 165] }
/** Kule menzili (harita birimi): oyundaki 750 birim × 600 / 14990. */
const TOWER_RANGE = (750 * 600) / 14990

const open = new Uint8Array(N * N)
grid.rows.forEach((row, y) => {
  for (let x = 0; x < N; x++) open[y * N + x] = row[x] === '.' ? 1 : 0
})

// Duvara uzaklık (hücre): iki geçişli mesafe dönüşümü (nav.ts ile aynı).
const clearance = new Float32Array(N * N)
for (let i = 0; i < N * N; i++) clearance[i] = open[i] ? 1e9 : 0
const relax = (i, x, y, dx, dy, w) => {
  const nx = x + dx
  const ny = y + dy
  const v = nx < 0 || ny < 0 || nx >= N || ny >= N ? 0 : clearance[ny * N + nx]
  if (v + w < clearance[i]) clearance[i] = v + w
}
for (let y = 0; y < N; y++)
  for (let x = 0; x < N; x++) {
    const i = y * N + x
    if (!clearance[i]) continue
    relax(i, x, y, -1, 0, 1); relax(i, x, y, 0, -1, 1); relax(i, x, y, -1, -1, 1.4); relax(i, x, y, 1, -1, 1.4)
  }
for (let y = N - 1; y >= 0; y--)
  for (let x = N - 1; x >= 0; x--) {
    const i = y * N + x
    if (!clearance[i]) continue
    relax(i, x, y, 1, 0, 1); relax(i, x, y, 0, 1, 1); relax(i, x, y, 1, 1, 1.4); relax(i, x, y, -1, 1, 1.4)
  }

const center = (i) => [((i % N) + 0.5) * CELL, (Math.floor(i / N) + 0.5) * CELL]
const cellOf = ([x, y]) => Math.min(N - 1, Math.max(0, Math.floor(y / CELL))) * N + Math.min(N - 1, Math.max(0, Math.floor(x / CELL)))

/** Noktaya en yakın, duvara en az 2 hücre uzak hücre (düğüm duvara oturmasın). */
function settleCell(p) {
  const c = cellOf(p)
  const cx = c % N
  const cy = Math.floor(c / N)
  for (let r = 0; r < N; r++) {
    let best = -1
    let bestD = Infinity
    for (let y = cy - r; y <= cy + r; y++)
      for (let x = cx - r; x <= cx + r; x++) {
        if (x < 0 || y < 0 || x >= N || y >= N || Math.max(Math.abs(x - cx), Math.abs(y - cy)) !== r) continue
        const i = y * N + x
        const d = Math.hypot(x - cx, y - cy)
        if (open[i] && clearance[i] >= 2 && d < bestD) {
          best = i
          bestD = d
        }
      }
    if (best >= 0) return best
  }
  throw new Error(`yürünebilir hücre yok: ${p}`)
}

// --- 1. Düğümler ---
const SIDES = ['blue', 'red']
const LANES = ['top', 'mid', 'bot']
const nodes = []
const add = (id, point, extra) => nodes.push({ id, point, ...extra })
for (const side of SIDES) add(`${side}-base`, BASE[side], { kind: 'base', side })
for (const side of SIDES)
  for (const lane of LANES)
    TOWERS[side][lane].forEach((p, tier) => add(`${side}-${lane}-${tier}`, p, { kind: 'tower', side, lane, tier }))
// Koridor ortası: iki dış kulenin ortası (lane fazının ön hattı, positions.ts laneFront).
for (const lane of LANES) add(`${lane}-center`, pathPoint(lane, (TOWER_S.blue[lane][0] + TOWER_S.red[lane][0]) / 2), { kind: 'lane', lane })
// Kule araları: bir tarafın dış-iç (front 1) ve iç-üs (front 2) kulelerinin ortası. Kule düşünce ön hat buraya kayar
// (§8.60): Kırmızı dış kulesi düştü → savaş hattı red-top-f1. Motorun "koridorda nerede" sorusunun cevabı bu düğümler.
for (const side of SIDES)
  for (const lane of LANES)
    for (const k of [1, 2])
      add(`${side}-${lane}-f${k}`, pathPoint(lane, (TOWER_S[side][lane][k - 1] + TOWER_S[side][lane][k]) / 2), { kind: 'lane', side, lane, front: k })
for (const side of SIDES) for (const camp of CAMP_KINDS) add(`${side}-${camp}`, JUNGLE[side][camp], { kind: 'camp', side, camp })
add('river-top', RIVER_SPOT.top, { kind: 'river', river: 'top' })
add('river-bot', RIVER_SPOT.bottom, { kind: 'river', river: 'bottom' })
add('pit-baron', PIT.baron, { kind: 'pit', pit: 'baron' })
add('pit-dragon', PIT.dragon, { kind: 'pit', pit: 'dragon' })

for (const n of nodes) {
  n.cell = settleCell(n.point)
  // Düğümün noktası: duvardaysa oturduğu hücrenin ortası, değilse kendisi.
  const c = cellOf(n.point)
  if (c !== n.cell) n.point = center(n.cell)
}

const inRegion = ([x, y], [x0, y0, x1, y1]) => x >= x0 && x <= x1 && y >= y0 && y <= y1
for (const n of nodes) for (const side of SIDES) if (inRegion(n.point, BASE_REGION[side])) n.base = side

// --- 2. Her düğümden en iyi yollar (Dijkstra, ikili yığın) ---
const STEPS = [[1, 0, 1], [-1, 0, 1], [0, 1, 1], [0, -1, 1], [1, 1, Math.SQRT2], [1, -1, Math.SQRT2], [-1, 1, Math.SQRT2], [-1, -1, Math.SQRT2]]

function search(start) {
  const cost = new Float64Array(N * N).fill(Infinity)
  const from = new Int32Array(N * N).fill(-1)
  const heap = [[0, start]]
  cost[start] = 0
  const push = (item) => {
    heap.push(item)
    let k = heap.length - 1
    while (k > 0) {
      const p = (k - 1) >> 1
      if (heap[p][0] <= heap[k][0]) break
      ;[heap[p], heap[k]] = [heap[k], heap[p]]
      k = p
    }
  }
  const pop = () => {
    const top = heap[0]
    const last = heap.pop()
    if (heap.length) {
      heap[0] = last
      let k = 0
      for (;;) {
        const l = 2 * k + 1
        const r = l + 1
        let m = k
        if (l < heap.length && heap[l][0] < heap[m][0]) m = l
        if (r < heap.length && heap[r][0] < heap[m][0]) m = r
        if (m === k) break
        ;[heap[m], heap[k]] = [heap[k], heap[m]]
        k = m
      }
    }
    return top
  }
  while (heap.length) {
    const [c, i] = pop()
    if (c > cost[i]) continue
    const x = i % N
    const y = Math.floor(i / N)
    for (const [dx, dy, w] of STEPS) {
      const nx = x + dx
      const ny = y + dy
      if (nx < 0 || ny < 0 || nx >= N || ny >= N) continue
      const j = ny * N + nx
      if (!open[j] || (dx && dy && (!open[y * N + nx] || !open[ny * N + x]))) continue
      const nc = c + w * (1 + 1 / Math.max(1, clearance[j]))
      if (nc < cost[j]) {
        cost[j] = nc
        from[j] = i
        push([nc, j])
      }
    }
  }
  return from
}

function cellsTo(from, goal) {
  const cells = []
  for (let i = goal; i !== -1; i = from[i]) cells.push(i)
  return cells.reverse()
}

/** Ramer-Douglas-Peucker: çizgiden `epsilon`'dan az sapan ara noktalar düşer. */
function simplify(points, epsilon) {
  if (points.length < 3) return points
  const [ax, ay] = points[0]
  const [bx, by] = points[points.length - 1]
  const length = Math.hypot(bx - ax, by - ay) || 1
  let worst = 0
  let index = 0
  for (let i = 1; i < points.length - 1; i++) {
    const d = Math.abs((bx - ax) * (ay - points[i][1]) - (ax - points[i][0]) * (by - ay)) / length
    if (d > worst) {
      worst = d
      index = i
    }
  }
  if (worst <= epsilon) return [points[0], points[points.length - 1]]
  return [...simplify(points.slice(0, index + 1), epsilon).slice(0, -1), ...simplify(points.slice(index), epsilon)]
}

const lengthOf = (pts) => pts.slice(1).reduce((s, p, i) => s + Math.hypot(p[0] - pts[i][0], p[1] - pts[i][1]), 0)
const round = (v) => Math.round(v * 10) / 10

// --- 3. Kenarlar ---
const edges = []
const searches = nodes.map((n) => search(n.cell))
for (let a = 0; a < nodes.length; a++)
  for (let b = a + 1; b < nodes.length; b++) {
    const cells = cellsTo(searches[a], nodes[b].cell)
    if (cells[0] !== nodes[a].cell) throw new Error(`${nodes[a].id} → ${nodes[b].id} yol yok`)
    const raw = cells.map(center)
    raw[0] = nodes[a].point
    raw[raw.length - 1] = nodes[b].point
    // Yol başka bir düğümün yanından geçiyorsa komşu değiller.
    const between = nodes.some((c, k) => k !== a && k !== b && raw.some((p) => Math.hypot(p[0] - c.point[0], p[1] - c.point[1]) < NEAR))
    if (between) continue
    const points = simplify(raw, 1)
    const base = SIDES.find((side) => raw.some((p) => inRegion(p, BASE_REGION[side])))
    // Menzilinden geçilen kuleler (uçlardaki hariç): ızgara yolunun hücreleriyle ölçülür (çizgiden daha doğru).
    const towers = nodes
      .filter((c, k) => c.kind === 'tower' && k !== a && k !== b)
      .filter((c) => raw.some((p) => Math.hypot(p[0] - c.point[0], p[1] - c.point[1]) < TOWER_RANGE))
      .map((c) => c.id)
    edges.push({ a, b, points, seconds: lengthOf(points) / WALK_SPEED, ...(base ? { base } : {}), ...(towers.length ? { towers } : {}) })
  }

// --- 4. Sağlama: grafikte en kısa süre, ızgaradaki doğrudan yolun süresinden ne kadar uzun ---
function graphSeconds(start, side) {
  const enemy = side === 'blue' ? 'red' : side === 'red' ? 'blue' : null
  const dist = nodes.map(() => Infinity)
  const done = nodes.map(() => false)
  dist[start] = 0
  for (;;) {
    let u = -1
    for (let i = 0; i < nodes.length; i++) if (!done[i] && dist[i] < Infinity && (u < 0 || dist[i] < dist[u])) u = i
    if (u < 0) break
    done[u] = true
    // Rakip üs kuralı: rakibin üs düğümünden devam edilmez, rakip üsten geçen kenara girilmez (varış hariç: sağlamada yok).
    if (enemy && nodes[u].base === enemy && u !== start) continue
    for (const e of edges) {
      if (e.a !== u && e.b !== u) continue
      if (enemy && e.base === enemy) continue
      const v = e.a === u ? e.b : e.a
      if (dist[u] + e.seconds < dist[v]) dist[v] = dist[u] + e.seconds
    }
  }
  return dist
}
let worst = { ratio: 0 }
let sum = 0
let count = 0
const unreachable = []
for (const side of [null, 'blue', 'red']) {
  for (let a = 0; a < nodes.length; a++) {
    const enemy = side === 'blue' ? 'red' : side === 'red' ? 'blue' : null
    if (enemy && nodes[a].base === enemy) continue
    const g = graphSeconds(a, side)
    for (let b = 0; b < nodes.length; b++) {
      if (a === b || (enemy && nodes[b].base === enemy)) continue
      if (g[b] === Infinity) {
        unreachable.push(`${side}: ${nodes[a].id} → ${nodes[b].id}`)
        continue
      }
      if (side) continue
      const direct = lengthOf(simplify(cellsTo(searches[a], nodes[b].cell).map(center), 1)) / WALK_SPEED
      const ratio = g[b] / Math.max(direct, 0.1)
      sum += ratio
      count++
      if (ratio > worst.ratio) worst = { ratio, from: nodes[a].id, to: nodes[b].id, graph: g[b], direct }
    }
  }
}
if (unreachable.length) throw new Error(`ulaşılamayan çiftler:\n${unreachable.slice(0, 20).join('\n')}`)

const graph = {
  version: 1,
  note: 'npm run mapgraph (web/scripts/build-map-graph.mjs) üretir; elle düzenlenmez. Koordinat: harita birimi (600×600, geometry.ts). seconds: yürüme süresi (oyun sn). base: kenar o tarafın üssünden geçer (rakip için geçiş yolu değil, §17.3). towers: kenar bu kulelerin menzilinden geçer (kule ayaktayken rakip için kapalı, §17.3).',
  walkSpeed: round(WALK_SPEED * 1000) / 1000,
  baseRegion: BASE_REGION,
  // `cell` (ızgara hücresi) sadece bu araçta: dosyaya girmez.
  nodes: nodes.map(({ id, point, cell: _cell, ...rest }) => ({ id, x: round(point[0]), y: round(point[1]), ...rest })),
  edges: edges.map((e) => ({
    a: nodes[e.a].id,
    b: nodes[e.b].id,
    seconds: round(e.seconds),
    ...(e.base ? { base: e.base } : {}),
    ...(e.towers ? { towers: e.towers } : {}),
    points: e.points.map((p) => [round(p[0]), round(p[1])]),
  })),
}
// Tek satırlık düğüm ve kenar kayıtları: dosya okunur, fark (diff) anlamlı kalır.
const lines = JSON.stringify(graph, null, 1)
writeFileSync(TARGET, lines + '\n')
console.log(`düğüm ${nodes.length}, kenar ${edges.length}, üsten geçen kenar ${edges.filter((e) => e.base).length}, kule menzilinden geçen ${edges.filter((e) => e.towers).length}`)
console.log(`grafik / doğrudan yol süresi: ortalama ${(sum / count).toFixed(3)}, en kötü ${worst.ratio.toFixed(2)} (${worst.from} → ${worst.to}: ${worst.graph?.toFixed(1)} sn / ${worst.direct?.toFixed(1)} sn)`)
