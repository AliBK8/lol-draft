import { renderToString } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { DraftState } from '../api/types'
import type { ActionResult } from '../live/useLobbyConnection'
import { PlanBoard } from './PlanBoard'

// Plan ekranı (§8.58): kilitledikten sonra "Kilidi aç" çıkar (rakip seçmeden önce başka plan seçilebilsin).
const draft = (extra: Partial<DraftState> = {}): DraftState => ({
  phase: 'plan', turn: null, step: null, deadline: null, actions: [], blueLineup: null, redLineup: null,
  blueLocked: true, redLocked: true, fearlessLocks: [], bluePlanChosen: false, redPlanChosen: false,
  bluePlanFits: null, redPlanFits: null, ...extra,
})

const act = async (): Promise<ActionResult> => ({ ok: true, error: null, message: null })
const render = (d: DraftState) => renderToString(<PlanBoard draft={d} me="blue" offsetMs={0} act={act} />)

describe('plan ekranı', () => {
  it('seçmeden önce kilitle, kilitledikten sonra kilidi aç', () => {
    expect(render(draft())).toContain('Planı kilitle')
    expect(render(draft())).not.toContain('Kilidi aç')

    const locked = render(draft({ bluePlanChosen: true }))
    expect(locked).toContain('Kilidi aç')
    expect(locked).toContain('Planını seçtin')
  })

  it('rakibin kilidi bana kilit açma düğmesi göstermez', () => {
    expect(render(draft({ redPlanChosen: true }))).not.toContain('Kilidi aç')
  })
})
