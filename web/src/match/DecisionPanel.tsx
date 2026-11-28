import { useState } from 'react'
import type { LiveState, Side } from '../api/types'
import { Countdown } from '../components/Countdown'
import type { ActionResult } from '../live/useLobbyConnection'
import { clock, type MatchState } from './timeline'
import type { DecisionOption, DecisionPrompt } from './types'

const OPTION: Record<DecisionOption, { name: string; line: string }> = {
  fight: { name: 'Savaş', line: 'Çukura git, takım savaşı' },
  trade: { name: 'Takas', line: 'Ejderi bırak, üst koridoru it' },
  split: { name: 'Split', line: 'Splitçi yanda, dört kişi grup' },
  group: { name: 'Grupla', line: 'Beş kişi tek koridorda' },
}

// Başlık: objektif kararında objektifin adı, geç oyunda "Geç oyun".
function title(prompt: DecisionPrompt): string {
  if (prompt.kind === 'lateGame') return 'Geç oyun'
  return prompt.objective === 'elder' ? 'Elder' : 'Ejder'
}

interface Props {
  prompt: DecisionPrompt
  /** Kararın sunucudaki durumu (son an, kim seçti); prompt'la aynı karar değilse panel bekler. */
  status: NonNullable<LiveState['decision']>
  state: MatchState
  /** Şampiyon → taraf (ayakta kalanları saymak için). */
  sides: Map<string, Side>
  you: Side
  offsetMs: number
  choose: (option: DecisionOption) => Promise<ActionResult>
}

// Karar anı (DESIGN.md §4.10 ②): oynatma durur, iki oyuncu gizli seçer. Doğru seçim duruma bağlı: panel o anın
// özetini (altın farkı, ejderler, ayakta kalanlar) gösterir; ne seçildiği iki taraf da seçince maç belgesinde.
export function DecisionPanel({ prompt, status, state, sides, you, offsetMs, choose }: Props) {
  const [mine, setMine] = useState<DecisionOption | null>(null)
  const [error, setError] = useState<string | null>(null)
  const opponent: Side = you === 'blue' ? 'red' : 'blue'
  const chosen = status[you === 'blue' ? 'blueChosen' : 'redChosen']
  const theirs = status[opponent === 'blue' ? 'blueChosen' : 'redChosen']

  // Senin gözünden: altın farkı, ejderler, ayakta kalanlar.
  const lead = you === 'blue' ? state.goldDiff : -state.goldDiff
  const alive = (side: Side) => [...sides].filter(([id, s]) => s === side && !state.dead.has(id)).length
  const name = title(prompt)

  async function pick(option: DecisionOption) {
    setMine(option)
    setError(null)
    const result = await choose(option)
    if (!result.ok) {
      setMine(null)
      setError(result.message)
    }
  }

  return (
    <div className="decision" role="dialog" aria-label={`${name} kararı`}>
      <div className="decision-head">
        <strong>{name} kararı</strong>
        <span className="muted small">{prompt.kind === 'lateGame' ? '3 dakika' : clock(prompt.fightT)}</span>
        <Countdown deadline={status.deadline} offsetMs={offsetMs} />
      </div>
      <p className="decision-facts small">
        <span className={lead >= 0 ? 'up' : 'down'}>
          Altın {lead >= 0 ? '+' : '−'}
          {Math.abs(lead).toLocaleString('tr-TR')}
        </span>
        <span>
          Ejder {state.dragons[you]}-{state.dragons[opponent]}
        </span>
        <span>
          Ayakta {alive(you)}v{alive(opponent)}
        </span>
      </p>
      <div className="decision-options">
        {prompt.options.map((option) => (
          <button
            key={option}
            className={`plan-card${mine === option ? ' chosen' : ''}`}
            disabled={chosen || mine !== null}
            onClick={() => void pick(option)}
          >
            <strong>{OPTION[option].name}</strong>
            <span className="muted small">{OPTION[option].line}</span>
          </button>
        ))}
      </div>
      <p className="decision-foot small muted">
        {chosen || mine ? 'Seçimin gitti · ' : ''}
        {theirs ? 'Rakip seçti' : 'Rakip düşünüyor…'}
      </p>
      {error && <p className="error small">{error}</p>}
    </div>
  )
}
