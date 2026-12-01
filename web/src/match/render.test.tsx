import { renderToString } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { Champion } from '../api/types'
import fixture from './__fixtures__/match.json'
import { MapView } from './MapView'
import { MatchPlayer } from './MatchPlayer'
import { MatchReport } from './MatchReport'
import { poseAt } from './tracks'
import { endTime, roster, stateAt } from './timeline'
import type { Replay } from './types'

// Tarayıcısız duman testi: bileşenler gerçek belgeyle çökmeden çizilir (efektler sunucu çiziminde çalışmaz).
const replay = fixture as unknown as Replay
const champions = new Map<string, Champion>(
  [...roster(replay).keys()].map((id) => [
    id,
    { id, name: id.toUpperCase(), roles: ['top'], offRole: { top: 0, jungle: 0, mid: 0, bot: 0, support: 0 } },
  ]),
)

describe('oynatıcı çizimi', () => {
  // Oynatıcı ilk çizimde bütün maçın yürüme yollarını hesaplar (buildTracks, A*; yollar önbelleğe girer): tek başına
  // ~0,4 sn, bütün paketle ~1 sn, makine meşgulken 5 sn'lik varsayılan sınırı aşıyordu. Sınır bu test için 20 sn.
  it('başlangıçta harita, 10 şampiyon ve 18 kule', { timeout: 20_000 }, () => {
    const html = renderToString(<MatchPlayer replay={replay} champions={champions} you="A" />)

    expect(html.match(/class="map-champ/g)).toHaveLength(10)
    expect(html.match(/class="map-tower/g)).toHaveLength(18)
    expect(html).toContain('00:00')
    // Karne sona kadar yok.
    expect(html).not.toContain('Altın kaynakları')
  })

  it('maç sonunda haritada yıkık kuleler ve işaretler', () => {
    const state = stateAt(replay, endTime(replay) - 5)
    const players = roster(replay)
    const placements = new Map(
      [...players].map(([id, c]) => [id, { side: c.side, placement: poseAt(replay.tracks![id], state.t, c.side, c.slot, state.dead.has(id)) }]),
    )
    const html = renderToString(<MapView state={state} events={replay.events} placements={placements} champions={champions} />)

    const lost = Object.values(state.towers.lost).flatMap((l) => Object.values(l)).reduce((a, b) => a + b, 0)
    expect(html.match(/map-tower down/g) ?? []).toHaveLength(lost)
    // İnhibitör, üçüncü kademe (üs kulesi) düşen koridorda yıkık: motorda ikisi tek yapı.
    const inhibitorsDown = Object.values(state.towers.lost).flatMap((l) => Object.values(l)).filter((n) => n > 2).length
    expect(html.match(/map-inhibitor down/g) ?? []).toHaveLength(inhibitorsDown)
    expect(html.match(/map-inhibitor/g) ?? []).toHaveLength(6)
  })

  // Sürüm 1 (iz yok, konumlu simülasyondan önce; DESIGN.md §17.11 S2): harita yok, sadece karne.
  it('eski sürüm maç: harita oynatılmaz, karne görünür', () => {
    const old = { ...replay, version: 1, tracks: undefined }
    const html = renderToString(<MatchPlayer replay={old} champions={champions} you="A" />)

    expect(html).toContain('eski bir sürümünde')
    expect(html).not.toContain('map-champ')
    expect(html).toContain('Altın kaynakları')
  })

  it('karne: kazanan, altın tablosu, kurallar; koltuğa göre "kazandın/kaybettin"', () => {
    const winnerSeat = replay.end.winner === 'blue' ? replay.blueTeam : replay.blueTeam === 'A' ? 'B' : 'A'
    const loserSeat = winnerSeat === 'A' ? 'B' : 'A'

    const won = renderToString(<MatchReport replay={replay} champions={champions} you={winnerSeat} />)
    const lost = renderToString(<MatchReport replay={replay} champions={champions} you={loserSeat} />)
    const neutral = renderToString(<MatchReport replay={replay} champions={champions} />)

    expect(won).toContain('Kazandın!')
    expect(lost).toContain('Kaybettin.')
    expect(neutral).toContain('kazandı')
    expect(won).toContain('Altın kaynakları')
    expect(won).toContain(replay.report.blue.total.toLocaleString('tr-TR'))
    expect(won).toContain('Draft kuralları')
  })
})
