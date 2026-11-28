import { useCallback, useEffect, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { api, ApiError } from '../api/http'
import type { TournamentState } from '../api/types'
import { TeamNameField } from '../components/TeamNameField'
import { seatName, tournamentBracket } from '../live/bracket'
import { activePairing, standing } from '../live/tournament'
import { Bracket } from '../screens/Bracket'
import { Invite, LobbyScreen } from '../screens/LobbyScreen'
import {
  loadLeftPairings,
  loadTeamName,
  loadTournament,
  saveLeftPairings,
  saveSession,
  saveTeamName,
  saveTournament,
  type Session,
  type TournamentSession,
} from '../session'

/** Turnuvanın durumu bu aralıkla sorulur (sunucu yayın yapmaz; §8.69). */
const POLL_MS = 2000

const ROUND: Record<'semifinal' | 'final', string> = { semifinal: 'Yarı final', final: 'Final' }

// Turnuva linki (/t/:code). Koltuğu olmayan "Katıl" görür (turnuva doluysa izler). Koltuğu olan: sırası gelen
// eşleşmenin lobisine girer (sıradan lobi ekranı, hazır ekranında turnuva ağacı); bekleyen ya da elenen panoyu görür.
export function TournamentPage() {
  const { code = '' } = useParams()
  const [me, setMe] = useState<TournamentSession | null>(() => loadTournament(code))
  const [state, setState] = useState<TournamentState | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [left, setLeft] = useState<number[]>(() => loadLeftPairings(code))
  const [match, setMatch] = useState<{ pairing: number; code: string; session: Session } | null>(null)

  useEffect(() => {
    let alive = true
    const load = async () => {
      try {
        const next = await api.getTournament(code)
        if (alive) {
          setState(next)
          setError(null)
        }
      } catch (e) {
        if (alive) setError(e instanceof ApiError ? e.message : 'Turnuvaya ulaşılamadı.')
      }
    }
    void load()
    const timer = setInterval(() => void load(), POLL_MS)
    return () => {
      alive = false
      clearInterval(timer)
    }
  }, [code])

  const leave = useCallback(
    (pairing: number) => {
      setLeft((current) => {
        const next = current.includes(pairing) ? current : [...current, pairing]
        saveLeftPairings(code, next)
        return next
      })
      setMatch(null)
    },
    [code],
  )

  const active = state && me ? activePairing(state, me.seat, left) : null

  // Sırası gelen eşleşmenin lobi bileti (her açılışta yenisi; eski token'la bağlı sekme etkilenmez).
  useEffect(() => {
    if (active === null || !me || match?.pairing === active) return
    let alive = true
    api
      .enterTournament(code, me.key, active)
      .then((ticket) => {
        if (!alive) return
        saveSession(ticket)
        setMatch({ pairing: active, code: ticket.code, session: { seat: ticket.seat, token: ticket.token } })
      })
      .catch((e) => {
        if (!alive) return
        // Lobisi kapanmış (gelmedik, süre doldu): o eşleşme bu oyuncu için bitti.
        if (e instanceof ApiError && e.code === 'no_match') leave(active)
        else setError(e instanceof ApiError ? e.message : 'Maça girilemedi.')
      })
    return () => {
      alive = false
    }
  }, [active, me, code, match, leave])

  if (!state) {
    return <p className="muted notice-line">{error ?? 'Turnuva yükleniyor…'}</p>
  }

  if (match && active === match.pairing && me) {
    const round = state.pairings[match.pairing].round
    return (
      <LobbyScreen
        key={match.code}
        code={match.code}
        session={match.session}
        tournament={{
          rounds: tournamentBracket(state, me.seat, match.pairing),
          title: ROUND[round],
          meta: <TournamentChips state={state} />,
          onLeave: () => leave(match.pairing),
        }}
      />
    )
  }

  if (!me) {
    return <JoinTournament code={code} state={state} onJoined={setMe} />
  }

  return <TournamentBoard state={state} seat={me.seat} error={error} />
}

function JoinTournament({
  code,
  state,
  onJoined,
}: {
  code: string
  state: TournamentState
  onJoined: (session: TournamentSession) => void
}) {
  const [name, setName] = useState(loadTeamName)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const full = state.seats.length === 4

  async function join() {
    setBusy(true)
    setError(null)
    try {
      const ticket = await api.joinTournament(code, name)
      saveTournament(ticket)
      saveTeamName(name)
      onJoined({ seat: ticket.seat, key: ticket.key })
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Beklenmeyen bir hata oldu.')
      setBusy(false)
    }
  }

  // Dolu turnuva: katılınamaz, izlenir.
  if (full) return <TournamentBoard state={state} seat={null} error={null} />

  return (
    <section className="card narrow join">
      <span className="eyebrow">Turnuva · {state.seats.length} / 4</span>
      <h1>Turnuvaya çağrıldın</h1>
      <p className="muted">
        Dört kişilik turnuva: dördüncü kişi girince kura çekilir, iki yarı final aynı anda oynanır, kazananlar finalde
        karşılaşır.
      </p>
      <TeamNameField value={name} onChange={setName} />
      <button className="primary big" disabled={busy} onClick={() => void join()}>
        {busy ? 'Katılıyor…' : 'Katıl'}
      </button>
      {error && <p className="error">{error}</p>}
    </section>
  )
}

// Bekleyen, elenen ya da izleyen oyuncunun ekranı: lobi (4 koltuk), canlı ağaç, durum, biten maçların linkleri.
function TournamentBoard({ state, seat, error }: { state: TournamentState; seat: number | null; error: string | null }) {
  const full = state.seats.length === 4
  const played = state.pairings.flatMap((p, i) =>
    p.games.map((id, g) => ({ id, label: `${ROUND[p.round]}${p.round === 'semifinal' ? ` ${i + 1}` : ''} · Maç ${g + 1}` })),
  )

  return (
    <section className="lobby tournament">
      {!full && (
        <Invite
          code={state.code}
          path="t"
          title="Oyuncular bekleniyor"
          text="Bu linki üç arkadaşına gönder; dördüncü kişi girince kura çekilir."
        />
      )}
      {error && <p className="conn-warn">{error}</p>}

      <div className="series-board">
        <div className="card lobby-roster">
          <h3 className="section-title">
            Turnuva <span className="muted">{state.seats.length} / 4</span>
          </h3>
          <ul>
            {[0, 1, 2, 3].map((index) => {
              const taken = state.seats.some((s) => s.index === index)
              const out = state.pairings.some((p) => (p.seatA === index || p.seatB === index) && p.winner !== null && p.winner !== index)
              return (
                <li key={index} className="lobby-row">
                  <span className="lobby-stripe" aria-hidden="true" />
                  <span className="lobby-info">
                    <strong>{taken ? seatName(state, index, seat) : 'Boş koltuk'}</strong>
                    <small>{index === seat && taken && state.seats.find((s) => s.index === index)?.name ? 'Sen' : ''}</small>
                  </span>
                  {state.champion === index && <span className="chip accent">Şampiyon</span>}
                  {out && <span className="chip">Elendi</span>}
                </li>
              )
            })}
          </ul>
        </div>
        <div className="card bracket-card">
          <Bracket
            rounds={tournamentBracket(state, seat)}
            meta={<TournamentChips state={state} />}
          />
        </div>
      </div>

      <div className="card next-game">
        <div>
          <span className="eyebrow">Turnuva</span>
          <h2>{standing(state, seat)}</h2>
        </div>
        {state.finished && (
          <Link className="button primary" to="/">
            Yeni turnuva aç
          </Link>
        )}
      </div>

      {played.length > 0 && (
        <div className="card">
          <h3 className="section-title">Oynanan maçlar</h3>
          <ol className="games">
            {played.map((g) => (
              <li key={g.id} className="game-row">
                <span className="game-no">{g.label}</span>
                <span className="game-actions">
                  <Link to={`/m/${g.id}`} target="_blank" className="share">
                    İzle
                  </Link>
                </span>
              </li>
            ))}
          </ol>
        </div>
      )}
    </section>
  )
}

// Turnuvanın formatları: ağacın ortasında (panoda ve maç lobisinin hazır ekranında).
function TournamentChips({ state }: { state: TournamentState }) {
  return (
    <span className="chips">
      <span className="chip accent">YF {state.semifinal.toUpperCase()}</span>
      <span className="chip accent">Final {state.final.toUpperCase()}</span>
      {state.fearless && <span className="chip accent">Fearless</span>}
    </span>
  )
}
