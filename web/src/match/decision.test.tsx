import { renderToString } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { Champion } from '../api/types'
import fixture from './__fixtures__/match.json'
import { DecisionPanel } from './DecisionPanel'
import { engagement } from './engagement'
import { PIT } from './geometry'
import { MatchPlayer } from './MatchPlayer'
import { roster, stateAt } from './timeline'
import type { LiveReplay, MatchEvent, Replay } from './types'

// Karar anları (DESIGN.md §4.10 ②): oynatıcı karar anında durur, rakipsiz objektife sadece alan takım gider.
const replay = fixture as unknown as Replay
const champions = new Map<string, Champion>(
  [...roster(replay).keys()].map((id) => [
    id,
    { id, name: id.toUpperCase(), roles: ['top'], offRole: { top: 0, jungle: 0, mid: 0, bot: 0, support: 0 } },
  ]),
)

const prompt = { index: 0, kind: 'dragon' as const, t: 13 * 60 + 30, fightT: 14 * 60 + 30, objective: 'dragon' as const, options: ['fight' as const, 'trade' as const], decider: null }

// Gerçek maçın karar anına kadarki kısmı.
const live: LiveReplay = {
  version: 1,
  gameNumber: 1,
  blueTeam: replay.blueTeam,
  events: replay.events.filter((e) => e.t < prompt.t),
  goldFrames: replay.goldFrames.filter((f) => f.minute <= 13),
  decision: prompt,
}

describe('karar anı', () => {
  it('rakipsiz ejderde çukura sadece alan takım gider', () => {
    const t = 20 * 60
    const objective: MatchEvent = { type: 'objective', t, text: 'Mavi ejderi rakipsiz aldı', objective: 'dragon', side: 'blue', probability: 1, contested: false }
    const events = [objective]
    const [blueId] = [...roster(replay)].find(([, c]) => c.side === 'blue')!
    const [redId] = [...roster(replay)].find(([, c]) => c.side === 'red')!

    const blue = engagement(events, t - 5, blueId, 'blue', 0)
    expect(blue).toEqual({ kind: 'fight', t, center: PIT.dragon })
    expect(engagement(events, t - 5, redId, 'red', 0)).toBeUndefined()
    // Savaşla alınan (eski kayıtlarda alan yok) objektifte iki takım da çukurda.
    const contested = engagement([{ ...objective, contested: undefined }], t - 5, redId, 'red', 0)
    expect(contested?.kind).toBe('fight')
  })

  it('canlı belgede oynatıcı karar anında biter sayılmaz: karne yok, panel karar anında', () => {
    const panel = (marker: string) => ({ t: prompt.t, render: () => <p>{marker}</p> })
    const html = renderToString(<MatchPlayer replay={live} champions={champions} you="A" hold={panel('PANEL')} />)

    expect(html.match(/class="map-champ/g)).toHaveLength(10)
    expect(html).not.toContain('Altın kaynakları')
    // Başlangıçta (t = 0) karar anına varılmadı: panel yok.
    expect(html).not.toContain('PANEL')
  })

  it('panel: senin gözünden altın, ejder, ayakta; seçtiysen seçenekler kapalı, rakibin durumu', () => {
    const state = stateAt(live, prompt.t)
    const sides = new Map([...roster(live)].map(([id, c]) => [id, c.side]))
    const status = { index: 0, kind: 'dragon' as const, t: prompt.t, deadline: '2026-11-28T12:00:15Z', blueChosen: true, redChosen: false }
    const choose = () => Promise.resolve({ ok: true, error: null, message: null })

    const blue = renderToString(<DecisionPanel prompt={prompt} status={status} state={state} sides={sides} you="blue" offsetMs={0} choose={choose} />)
    const red = renderToString(<DecisionPanel prompt={prompt} status={status} state={state} sides={sides} you="red" offsetMs={0} choose={choose} />)

    expect(blue).toContain('Ejder kararı')
    expect(blue).toContain('Savaş')
    expect(blue).toContain('Takas')
    // Mavi seçti: kendi düğmeleri kapalı, rakip (Kırmızı) düşünüyor.
    expect(blue.match(/disabled=""/g)).toHaveLength(2)
    expect(blue).toContain('Rakip düşünüyor')
    expect(red).not.toContain('disabled=""')
    expect(red).toContain('Rakip seçti')
    // Geç oyun kararı: kendi başlığı ve seçenekleri.
    const late = { ...prompt, kind: 'lateGame' as const, objective: null, options: ['split' as const, 'group' as const] }
    const lateHtml = renderToString(<DecisionPanel prompt={late} status={{ ...status, kind: 'lateGame' }} state={state} sides={sides} you="red" offsetMs={0} choose={choose} />)
    expect(lateHtml).toContain('Geç oyun kararı')
    expect(lateHtml).toContain('Split')
    expect(lateHtml).toContain('Grupla')
    expect(lateHtml).not.toContain('Savaş')
    // Savaş sonrası (§8.64, tek taraflı): seçen kazanan (Kırmızı); Mavi bekler, düğmeleri kapalı.
    const chase = { ...prompt, kind: 'chase' as const, objective: null, options: ['chase' as const, 'push' as const], decider: 'red' as const }
    const oneSided = { ...status, kind: 'chase' as const, blueChosen: true, redChosen: false }
    const waiting = renderToString(<DecisionPanel prompt={chase} status={oneSided} state={state} sides={sides} you="blue" offsetMs={0} choose={choose} />)
    const deciding = renderToString(<DecisionPanel prompt={chase} status={oneSided} state={state} sides={sides} you="red" offsetMs={0} choose={choose} />)
    expect(waiting).toContain('Savaş sonrası kararı')
    expect(waiting.match(/disabled=""/g)).toHaveLength(2)
    expect(waiting).toContain('Kararı rakip veriyor')
    expect(deciding).not.toContain('disabled=""')
    expect(deciding).toContain('Kovala')
    expect(deciding).toContain('Kuleye dön')
    expect(deciding).toContain('Kararı sen veriyorsun')
    // Ace: kendi başlığı ve seçenekleri.
    const ace = { ...chase, kind: 'ace' as const, options: ['finish' as const, 'reset' as const] }
    const aceHtml = renderToString(<DecisionPanel prompt={ace} status={{ ...oneSided, kind: 'ace' }} state={state} sides={sides} you="red" offsetMs={0} choose={choose} />)
    expect(aceHtml).toContain('Rakip dağıldı kararı')
    expect(aceHtml).toContain('Bitir')
    expect(aceHtml).toContain('Reset')
    // Altın farkı iki tarafta ters işaretli.
    const lead = Math.abs(state.goldDiff).toLocaleString('tr-TR')
    expect(blue).toContain(lead)
    expect(red).toContain(lead)
  })
})
