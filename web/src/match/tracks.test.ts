import { describe, expect, it } from 'vitest'
import fixture from './__fixtures__/match.json'
import { BASE, PIT, WALK_SPEED, type Point } from './geometry'
import { walkable } from './nav'
import { endTime, roster, stateAt } from './timeline'
import { poseAt } from './tracks'
import type { Replay } from './types'

// Motorun izi ekranda (DESIGN.md §17.8). Belge: iki geliştirme rakibinin oynadığı gerçek maç (sürüm 2, izli).
const replay = fixture as unknown as Replay
const players = roster(replay)
const at = (id: string, t: number) => {
  const c = players.get(id)!
  return poseAt(replay.tracks![id], t, c.side, c.slot, stateAt(replay, t).dead.has(id))
}
const dist = (a: Point, b: Point) => Math.hypot(a[0] - b[0], a[1] - b[1])

describe('iz (motorun yürüyüşü)', () => {
  it('her şampiyonun izi var, kendi üssünden başlar', () => {
    expect(Object.keys(replay.tracks!)).toHaveLength(10)
    for (const [id, c] of players) {
      expect(replay.tracks![id][0][2]).toBe(`${c.side}-base`)
      expect(dist(at(id, 0).point, BASE[c.side])).toBeLessThan(40)
    }
  })

  it('ışınlanma yok: yarım sn arası en fazla koşma hızı (+ diziliş kayması); tek istisna kendi üssüne (doğma, recall)', () => {
    const step = 0.5
    const max = WALK_SPEED * 2 * step + 12
    for (const [id, c] of players) {
      for (let t = step; t <= endTime(replay); t += step) {
        const a = at(id, t - step).point
        const b = at(id, t).point
        if (dist(a, b) > max) expect(dist(b, BASE[c.side]), `${id} ${t}`).toBeLessThan(40)
      }
    }
  })

  it('hiçbir an duvarda değil', () => {
    for (const [id] of players)
      for (let t = 0; t <= endTime(replay); t += 1) expect(walkable(at(id, t).point), `${id} ${t}`).toBe(true)
  })

  // Motor ikisini aynı düğüme yürütür; aradaki mesafe düğümdeki görsel diziliş (iki takım karşılıklı, ~100 birim).
  it('kill anında katil kurbanın yanında', () => {
    const kills = replay.events.filter((e) => e.type === 'kill')
    const near = kills.filter((k) => k.type === 'kill' && dist(at(k.killer, k.t).point, at(k.victim, k.t - 0.01).point) < 100)
    expect(near.length / kills.length).toBeGreaterThan(0.8)
  })

  // Diziliş savaştan 2 sn sonra: yetişemeyip hızlanan tam savaş anında varır (2. adımda böyle; 3. adımda yetişemeyen
  // savaşa girmeyecek, §17.6), düğümden diziliş yerine 1,5 sn'de kayar. Dar ejder çukurunda 10 ikon (çap 26) düz
  // görüş hattında sığmaz, aralık daralır: üst üste binmez ama sıkışık durur (eşik 5).
  it('savaşlı objektif anında yaşayanlar çukurda, sonra dizilişte üst üste binmeden', () => {
    const objectives = replay.events.filter((e) => e.type === 'objective' && e.objective !== 'finalFight' && e.contested !== false)
    expect(objectives.length).toBeGreaterThan(0)
    for (const o of objectives) {
      if (o.type !== 'objective') continue
      const alive = [...players.keys()].map((id) => at(id, o.t)).filter((p) => !p.dead)
      // 2 kat hızla da yetişemeyen yolda kalır (2. adımın sınırı; 3. adımda o savaşa girmeyecek): çoğunluk çukurda.
      const inPit = alive.filter((p) => dist(p.point, PIT[o.objective]) < 80)
      expect(inPit.length / alive.length).toBeGreaterThanOrEqual(0.8)
      const after = [...players.keys()].map((id) => at(id, o.t + 2)).filter((p) => !p.dead)
      for (let i = 0; i < after.length; i++)
        for (let j = i + 1; j < after.length; j++) expect(dist(after[i].point, after[j].point)).toBeGreaterThan(5)
    }
  })
})
