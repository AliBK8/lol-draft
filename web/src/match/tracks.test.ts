import { describe, expect, it } from 'vitest'
import fixture from './__fixtures__/match.json'
import { BASE, PIT, RIVER_SPOT, WALK_SPEED, type Point } from './geometry'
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

  // TP (§17.11 S1): top laner çukurun nehrine (ward) ışınlanabilir.
  it('ışınlanma yok: yarım sn arası en fazla koşma hızı (+ diziliş kayması); istisna kendi üssü (doğma, recall) ve TP', () => {
    const step = 0.5
    const max = WALK_SPEED * 2 * step + 12
    const wards = [RIVER_SPOT.top, RIVER_SPOT.bottom]
    for (const [id, c] of players) {
      for (let t = step; t <= endTime(replay); t += step) {
        const a = at(id, t - step).point
        const b = at(id, t).point
        if (dist(a, b) <= max) continue
        const tp = c.slot === 0 && wards.some((w) => dist(b, w) < 40)
        if (!tp) expect(dist(b, BASE[c.side]), `${id} ${t}`).toBeLessThan(40)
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

  // Konumlu simülasyon (§17.12): savaşa yetişemeyen yola çıkmaz, geç gelen yolda; ama savaşın her kill'inde katil ve
  // kurban savaş yerinde (uzaktan kill yok). Düğümde en az 1,5 sn'dir bekleyenler üst üste binmez (dar ejder çukurunda
  // 10 ikon düz görüş hattında sığmaz, aralık daralır: eşik 3).
  it('savaşlı objektifte kill alan ve düşen çukurda; bekleyenler dizilişte üst üste binmez', () => {
    const objectives = replay.events.filter((e) => e.type === 'objective' && e.objective !== 'finalFight' && e.contested !== false)
    expect(objectives.length).toBeGreaterThan(0)
    for (const o of objectives) {
      if (o.type !== 'objective') continue
      const kills = replay.events.filter((k) => k.type === 'kill' && k.t >= o.t && k.t <= o.t + 30 && k.lane === null
        && (k.text.includes('Takım savaşında') || k.text.includes('arkadan dolandı')))
      for (const k of kills) {
        if (k.type !== 'kill') continue
        expect(dist(at(k.killer, k.t).point, PIT[o.objective]), `${k.text} @${k.t}`).toBeLessThan(90)
        expect(dist(at(k.victim, k.t - 0.01).point, PIT[o.objective]), `${k.text} @${k.t}`).toBeLessThan(90)
      }
      const settled = (id: string, t: number) => {
        const last = [...replay.tracks![id]].reverse().find((s) => s[0] <= t)!
        return t - last[1] >= 1.5 && dist(at(id, t).point, PIT[o.objective]) < 90
      }
      const after = [...players.keys()].filter((id) => settled(id, o.t + 2)).map((id) => at(id, o.t + 2)).filter((p) => !p.dead)
      for (let i = 0; i < after.length; i++)
        for (let j = i + 1; j < after.length; j++) expect(dist(after[i].point, after[j].point)).toBeGreaterThan(3)
    }
  })
})
