import { describe, expect, it } from 'vitest'
import graph from '../../../data/map-graph.json'
import { walkable } from './nav'

// Yürüme grafiği (DESIGN.md §17.3): npm run mapgraph üretir; motor süreyi, ekran çizgiyi okur. Dosya elle bozulursa
// ya da görsel / geometri değişip yeniden üretilmezse burada yakalanır.
type Side = 'blue' | 'red'
const nodes = new Map(graph.nodes.map((n) => [n.id, n]))

/** Grafikte en kısa süreler; `side` verilirse rakip üs kuralıyla (rakip üs düğümünden devam yok, üsten geçen kenar yok). */
function seconds(from: string, side?: Side): Map<string, number> {
  const enemy = side === 'blue' ? 'red' : side === 'red' ? 'blue' : undefined
  const dist = new Map([[from, 0]])
  const done = new Set<string>()
  for (;;) {
    let u: string | undefined
    for (const [id, d] of dist) if (!done.has(id) && (u === undefined || d < dist.get(u)!)) u = id
    if (u === undefined) return dist
    done.add(u)
    if (enemy && nodes.get(u)!.base === enemy && u !== from) continue
    for (const e of graph.edges) {
      if ((e.a !== u && e.b !== u) || (enemy && e.base === enemy)) continue
      const v = e.a === u ? e.b : e.a
      const d = dist.get(u)! + e.seconds
      if (d < (dist.get(v) ?? Infinity)) dist.set(v, d)
    }
  }
}

describe('yürüme grafiği', () => {
  it('kenarlar var olan düğümleri bağlar, çizgi düğümden düğüme gider, süre çizginin uzunluğu', () => {
    for (const e of graph.edges) {
      const a = nodes.get(e.a)!
      const b = nodes.get(e.b)!
      expect(a && b).toBeTruthy()
      expect(e.points[0]).toEqual([a.x, a.y])
      expect(e.points[e.points.length - 1]).toEqual([b.x, b.y])
      const length = e.points.slice(1).reduce((s, p, i) => s + Math.hypot(p[0] - e.points[i][0], p[1] - e.points[i][1]), 0)
      expect(e.seconds).toBeCloseTo(length / graph.walkSpeed, 0)
    }
  })

  it('düğümler ve kenar köşeleri yürünebilir yerde', () => {
    for (const n of graph.nodes) expect(walkable([n.x, n.y]), n.id).toBe(true)
    for (const e of graph.edges) for (const p of e.points) expect(walkable(p as [number, number]), `${e.a}-${e.b}`).toBe(true)
  })

  it('rakip üs kuralıyla da her takım her düğüme ulaşır (rakip üs düğümleri hariç)', () => {
    for (const side of ['blue', 'red'] as const) {
      const enemy = side === 'blue' ? 'red' : 'blue'
      const targets = graph.nodes.filter((n) => n.base !== enemy)
      for (const from of targets) {
        const dist = seconds(from.id, side)
        for (const to of targets) expect(dist.has(to.id), `${side}: ${from.id} → ${to.id}`).toBe(true)
      }
    }
  })

  it('örnek süreler gerçek haritayla uyumlu (KONUM.md §17.2: top → ejder ~36 sn, bot → ejder ~15 sn)', () => {
    expect(seconds('blue-top-0').get('pit-dragon')).toBeGreaterThan(30)
    expect(seconds('blue-top-0').get('pit-dragon')).toBeLessThan(42)
    expect(seconds('blue-bot-0').get('pit-dragon')).toBeLessThan(20)
  })

  it('kırmızı bot koridorundan Herald\'a mavi üsten geçmez (teşhisteki yol), yine de ~40 sn içinde varır', () => {
    // Kuralla bulunan süre kuralsız en kısa süreyle aynı: en kısa yol zaten mid'den; eski ekrandaki üs yolu duvar
    // cezasının yan etkisiydi (§17.2).
    const ruled = seconds('blue-bot-0', 'red').get('pit-baron')!
    expect(ruled).toBeLessThan(40)
    expect(ruled).toBeCloseTo(seconds('blue-bot-0').get('pit-baron')!, 0)
  })
})
