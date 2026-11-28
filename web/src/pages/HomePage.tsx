import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, ApiError } from '../api/http'
import type { Format } from '../api/types'
import { TeamNameField } from '../components/TeamNameField'
import { WINS_TO_TAKE } from '../live/series'
import { loadTeamName, saveSession, saveTeamName, saveTournament } from '../session'
import { HomeBackdrop } from './HomeBackdrop'

const FORMATS: { id: Format; label: string }[] = [
  { id: 'bo1', label: 'Tek maç' },
  { id: 'bo3', label: `İlk ${WINS_TO_TAKE.bo3} galibiyet` },
  { id: 'bo5', label: `İlk ${WINS_TO_TAKE.bo5} galibiyet` },
]

const STEPS: [string, string][] = [
  ['Lobiyi aç', 'Formatı seç, tek tıkla açılır. Kayıt yok.'],
  ['Linki at', 'Linki açan arkadaşın rakip koltuğa oturur.'],
  ['Draft yap', 'Turnuva sırası: ban, pick, swap. Her adım 30 sn.'],
  ['Maçı izle', 'Motor maçı oynar, siz haritada izlersiniz.'],
]

type Mode = 'series' | 'tournament'

// Lobi aç: format + fearless → token → davet linkinin sayfasına (açan A koltuğunda). Turnuva (§8.69): yarı final ve
// final formatı ayrı → turnuva bileti → turnuva linkinin sayfasına (açan koltuk 0).
export function HomePage() {
  const navigate = useNavigate()
  const [mode, setMode] = useState<Mode>('series')
  const [format, setFormat] = useState<Format>('bo3')
  const [finalFormat, setFinalFormat] = useState<Format>('bo3')
  const [fearless, setFearless] = useState(false)
  const [name, setName] = useState(loadTeamName)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  // Her format fearless'la açılabilir: 170'lik havuzda bo5'in son maçından önce 40 kilit olur,
  // geriye 130 şampiyon kalır (en az 20 gerekir; sunucu da denetler, DESIGN.md §8.3).
  async function create() {
    setBusy(true)
    setError(null)
    try {
      if (mode === 'tournament') {
        const ticket = await api.createTournament(format, finalFormat, fearless, name)
        saveTournament(ticket)
        saveTeamName(name)
        navigate(`/t/${ticket.code}`)
        return
      }
      const ticket = await api.createLobby(format, fearless, name)
      saveSession(ticket)
      saveTeamName(name)
      navigate(`/l/${ticket.code}`)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Beklenmeyen bir hata oldu.')
      setBusy(false)
    }
  }

  return (
    <div className="home">
      <HomeBackdrop />

      <section className="home-hero">
        <span className="eyebrow">Turnuva draft'ı · arkadaşınla</span>
        <h1>
          Draft'ı siz yapın,
          <br />
          <span className="grad">maçı motor oynasın.</span>
        </h1>
        <p className="lead">
          Ban, pick, bo1/bo3/bo5 ve fearless. Draft bitince maç simüle edilir; şampiyonları haritada, olayları akışta
          izlersiniz. Sonunda "neden kazandın?" karnesi.
        </p>
        <ol className="steps">
          {STEPS.map(([title, text], i) => (
            <li key={title}>
              <span className="step-no">{i + 1}</span>
              <span>
                <strong>{title}</strong>
                <small>{text}</small>
              </span>
            </li>
          ))}
        </ol>
      </section>

      <section className="card create">
        <h2>{mode === 'tournament' ? 'Yeni turnuva' : 'Yeni seri'}</h2>

        <fieldset className="modes">
          <legend className="sr-only">Mod</legend>
          {(
            [
              ['series', 'Seri', '2 kişi'],
              ['tournament', 'Turnuva', '4 kişi'],
            ] as const
          ).map(([id, title, note]) => (
            <label key={id} className={mode === id ? 'mode on' : 'mode'}>
              <input className="sr-only" type="radio" name="mode" checked={mode === id} onChange={() => setMode(id)} />
              <strong>{title}</strong>
              <small>{note}</small>
            </label>
          ))}
        </fieldset>

        <TeamNameField value={name} onChange={setName} />

        <FormatPicker
          legend={mode === 'tournament' ? 'Yarı final' : 'Format'}
          name="format"
          value={format}
          onChange={setFormat}
        />
        {mode === 'tournament' && (
          <FormatPicker legend="Final" name="final-format" value={finalFormat} onChange={setFinalFormat} />
        )}

        <label className={fearless ? 'toggle-card on' : 'toggle-card'}>
          <input
            className="sr-only"
            type="checkbox"
            checked={fearless}
            onChange={(e) => setFearless(e.target.checked)}
          />
          <span className="toggle-text">
            <strong>Fearless</strong>
            <small>Seçilen şampiyon serinin geri kalanında iki takıma da kapanır.</small>
          </span>
          <span className="switch" aria-hidden="true" />
        </label>

        <button className="primary big" disabled={busy} onClick={create}>
          {busy ? 'Açılıyor…' : mode === 'tournament' ? 'Turnuva aç' : 'Lobi aç'}
        </button>
        <p className="muted small hint">
          {mode === 'tournament'
            ? 'Dördüncü kişi girince kura çekilir; iki yarı final aynı anda, kazananlar finalde. En fazla 3 saat.'
            : 'Açan A koltuğuna oturur. Lobi en fazla 2 saat açık kalır.'}
        </p>
        {error && <p className="error">{error}</p>}
      </section>
    </div>
  )
}

function FormatPicker(props: { legend: string; name: string; value: Format; onChange: (format: Format) => void }) {
  const { legend, name, value, onChange } = props
  return (
    <fieldset className="formats">
      <legend>{legend}</legend>
      {FORMATS.map((f) => (
        <label key={f.id} className={value === f.id ? 'format on' : 'format'}>
          <input
            className="sr-only"
            type="radio"
            name={name}
            value={f.id}
            checked={value === f.id}
            onChange={() => onChange(f.id)}
          />
          <strong>{f.id.toUpperCase()}</strong>
          <small>{f.label}</small>
        </label>
      ))}
    </fieldset>
  )
}
