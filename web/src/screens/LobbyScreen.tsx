import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import type { Champion, LobbyState, Seat, Side } from '../api/types'
import { Countdown } from '../components/Countdown'
import type { SeriesHeader } from '../live/seriesHeader'
import { useChampions } from '../live/champions'
import { mySide } from '../live/draft'
import { loadRevealed, saveRevealed, visibleScore } from '../live/reveal'
import { seriesBracket, type BracketRound } from '../live/bracket'
import { WINS_TO_TAKE } from '../live/series'
import { useLobbyConnection, type ActionResult } from '../live/useLobbyConnection'
import { DecisionPanel } from '../match/DecisionPanel'
import { MatchPlayer, type Hold } from '../match/MatchPlayer'
import { roster } from '../match/timeline'
import type { LiveReplay, Replay } from '../match/types'
import { useReplay } from '../match/useReplay'
import { clearRejoinToken, clearSession, type Session } from '../session'
import { Bracket } from './Bracket'
import { DraftBoard } from './DraftBoard'
import { PlanBoard } from './PlanBoard'
import { SwapBoard } from './SwapBoard'

const FORFEIT_MS = 2 * 60_000 // Domain/Lobby.ForfeitAfter

/**
 * Turnuvanın maç lobisi (§8.69): hazır ekranında bütün turnuva ağacı (bu eşleşmenin kutusu `current`), seri bitince ya da
 * lobi kapanınca "Turnuvaya dön".
 */
export interface LobbyTournament {
  rounds: BracketRound[]
  /** Eşleşmenin turu ("Yarı final", "Final"). */
  title: string
  /** Ağacın ortasındaki turnuva bilgisi (yarı final ve final formatı); bu serinin formatı değil. */
  meta: ReactNode
  onLeave: () => void
}

// Canlı lobi (DESIGN.md §8.18): hub'dan gelen durum neyse o çizilir. Draft varsa draft/swap, yoksa seri paneli.
export function LobbyScreen({ code, session, tournament }: { code: string; session: Session; tournament?: LobbyTournament }) {
  const { lobby, status, closed, offsetMs, matches, live, act, opponentPreview, preview } = useLobbyConnection(session.token)
  const champions = useChampions()
  const [revealed, setRevealed] = useState(() => loadRevealed(code))
  // Elle açılan eski maç (izlenmiş olanlar); izlenmemiş maç varsa o kendiliğinden açılır.
  const [watching, setWatching] = useState<number | null>(null)

  function reveal(count: number) {
    setRevealed(count)
    saveRevealed(code, count)
  }

  // Lobi kapandı: token da koltuk anahtarı da artık işe yaramaz (linki yeniden açan "Katıl" görür, lobi yok der).
  useEffect(() => {
    if (!closed) return
    clearSession(code)
    clearRejoinToken(code)
  }, [closed, code])

  if (closed) {
    return (
      <section className="card narrow notice">
        <h2>Lobi kapandı</h2>
        <p className="muted">2 saat doldu, uzun süre hareket olmadı ya da iki oyuncu da ayrıldı.</p>
        {tournament ? (
          <button className="primary" onClick={tournament.onLeave}>
            Turnuvaya dön
          </button>
        ) : (
          <Link className="button primary" to="/">
            Yeni seri aç
          </Link>
        )}
      </section>
    )
  }
  if (!lobby || !champions) {
    return (
      <p className="muted notice-line">
        {status === 'failed' ? 'Lobiye bağlanılamadı. Sayfayı yenile.' : 'Bağlanıyor…'}
      </p>
    )
  }

  const me = mySide(lobby, session.seat)
  const score = visibleScore(lobby, revealed)
  const draft = lobby.draft
  // Oynanmış ama izlenmemiş ilk maç: MatchReady gelince iki oyuncu da oynatıcıya geçer (skor bitince açılır, §8.15).
  const pending = revealed < lobby.games.length ? revealed : null
  const viewing = draft ? null : (watching ?? pending)
  // Ban/pick ve maç ekranında ayrı seri bandı yok: adlar, seri skoru ve bağlantı o ekranın kendi bandında (§8.37).
  // Swap (§8.56) ve plan fazı (§8.43) da kendi tabelasında.
  const banPick = draft !== null && draft.phase !== 'swap' && draft.phase !== 'plan' && draft.phase !== 'completed'
  // Oynanmakta olan maç (§4.10 ②): karar anına kadarki belge (MatchProgress) bu maçınsa oynatılır.
  const liveTape = lobby.live && live?.gameNumber === lobby.live.gameNumber ? live : null
  const ownBand =
    banPick || draft?.phase === 'swap' || draft?.phase === 'plan' || viewing !== null || lobby.live !== null
  // Hazır ekranı (§8.68): adlar ve skor ağaç kutusunda, ayrı seri bandı yok.
  const board = !draft && viewing === null && lobby.isFull

  return (
    <section className="lobby">
      {!ownBand && !board && (
        <SeriesBand
          lobby={lobby}
          you={session.seat}
          offsetMs={offsetMs}
          winsA={score.winsA}
          winsB={score.winsB}
          hidden={revealed < lobby.games.length}
          compact={draft !== null}
        />
      )}
      {status !== 'connected' && <p className="conn-warn">Bağlantı koptu, yeniden bağlanıyor…</p>}

      {!lobby.isFull && <Invite code={code} />}

      {draft && banPick && (
        <DraftBoard
          key={lobby.gameNumber}
          draft={draft}
          me={me}
          header={seriesHeader(lobby, lobby.blueTeam, score, offsetMs)}
          champions={champions}
          offsetMs={offsetMs}
          act={act}
          opponentPreview={opponentPreview}
          sendPreview={preview}
        />
      )}
      {draft?.phase === 'swap' && (
        <SwapBoard
          draft={draft}
          me={me}
          champions={champions}
          offsetMs={offsetMs}
          act={act}
          header={seriesHeader(lobby, lobby.blueTeam, score, offsetMs)}
        />
      )}
      {draft?.phase === 'plan' && (
        <PlanBoard
          key={lobby.gameNumber}
          draft={draft}
          me={me}
          header={seriesHeader(lobby, lobby.blueTeam, score, offsetMs)}
          offsetMs={offsetMs}
          act={act}
        />
      )}
      {/* Canlı ve oynanmış maç aynı yerde, aynı anahtarla (maç numarası): maç bitince oynatıcı kaldığı yerden tam
          belgeyle sürer (yeniden başlamaz). */}
      {lobby.live ? (
        <GameViewer
          key={`game-${lobby.live.gameNumber}`}
          number={lobby.live.gameNumber}
          matchId={null}
          live={liveTape}
          hold={liveTape ? holdFor(liveTape, lobby.live, mySideIn(lobby, session.seat), offsetMs, act) : undefined}
          champions={champions}
          you={session.seat}
          header={seriesHeader(lobby, lobby.blueTeam, score, offsetMs)}
          onFinished={() => {}}
        />
      ) : viewing !== null && (
        <GameViewer
          key={`game-${lobby.games[viewing].number}`}
          number={lobby.games[viewing].number}
          matchId={lobby.games[viewing].match}
          known={matches.find((m) => m.id === lobby.games[viewing].match)}
          champions={champions}
          you={session.seat}
          header={seriesHeader(lobby, lobby.games[viewing].blue, score, offsetMs)}
          onFinished={() => {
            // Bitince skor açılır; oynatıcı karneyle açık kalır (yoksa "izlenmemiş" listesi boşalınca hemen kapanırdı).
            if (viewing === revealed) {
              setWatching(viewing)
              reveal(revealed + 1)
            }
          }}
          onClose={watching !== null || viewing < revealed ? () => setWatching(null) : undefined}
        />
      )}
      {board && (
        <SeriesPanel
          lobby={lobby}
          you={session.seat}
          revealed={revealed}
          offsetMs={offsetMs}
          onWatch={setWatching}
          act={act}
          tournament={tournament}
        />
      )}
    </section>
  )
}

// Seri bandı: solda A, ortada skor, sağda B. Draft ya da maç açıkken incelir (compact), ekranı onlara bırakır.
function SeriesBand(props: {
  lobby: LobbyState
  you: Seat
  offsetMs: number
  winsA: number
  winsB: number
  hidden: boolean
  compact: boolean
}) {
  const { lobby, you, offsetMs, winsA, winsB, hidden, compact } = props
  return (
    <header className={compact ? 'series-band compact' : 'series-band'}>
      <SeatCard lobby={lobby} seat="A" you={you} offsetMs={offsetMs} />
      <div className="series-center">
        <div className="chips">
          <span className="chip accent">{lobby.format.toUpperCase()}</span>
          {lobby.fearless && <span className="chip accent">Fearless</span>}
        </div>
        <div className="series-score" aria-label={`Skor: A ${winsA}, B ${winsB}`}>
          <b>{winsA}</b>
          <span>–</span>
          <b>{winsB}</b>
        </div>
        {!compact && (
          <small className="muted">
            {hidden ? 'İzlenmemiş maç var' : `İlk ${WINS_TO_TAKE[lobby.format]} galibiyet seriyi alır`}
          </small>
        )}
      </div>
      <SeatCard lobby={lobby} seat="B" you={you} offsetMs={offsetMs} />
    </header>
  )
}

function SeatCard({ lobby, seat, you, offsetMs }: { lobby: LobbyState; seat: Seat; you: Seat; offsetMs: number }) {
  const state = lobby.seats.find((s) => s.seat === seat)
  // Bu maçta hangi renk (renkler her maç değişir); seri bittiyse renk yok. Renk adın dış kenarındaki şeritte.
  const side: Side | null = lobby.winner ? null : lobby.blueTeam === seat ? 'blue' : 'red'
  const classes = ['seat-card', seat === 'B' ? 'right' : '', side ?? '', state?.connected ? 'on' : '', state ? '' : 'empty']
  const who = seat === you ? 'Sen' : 'Rakip'
  // Ad yoksa büyük yazı "Sen"/"Rakip"; ad varsa o, "Sen"/"Rakip" küçük satıra iner.
  const title = !state ? 'Rakip bekleniyor' : (state.name ?? who)
  const sideLabel = side === 'blue' ? 'mavi' : side === 'red' ? 'kırmızı' : null

  return (
    <div className={classes.join(' ').replace(/\s+/g, ' ').trim()} title={sideLabel ? `Bu maçta ${sideLabel}` : undefined}>
      <span className="seat-stripe" aria-hidden="true" />
      <span className="seat-info">
        <strong className="seat-name">{title}</strong>
        {state && (
          <small>
            <SeatPresence lobby={lobby} seat={seat} offsetMs={offsetMs} label={state.name ? who : null} />
            {sideLabel && <span className="sr-only"> · bu maçta {sideLabel}</span>}
          </small>
        )}
      </span>
    </div>
  )
}

/**
 * Koltuğun bağlantı durumu: yeşil/kırmızı nokta, varsa etiket ("Sen"/"Rakip"), koptuysa "Bağlı değil" ve hükmen
 * sayacı. Seri bandında ve draft/maç bandında (§8.37) aynı parça.
 */
function SeatPresence(props: {
  lobby: LobbyState
  seat: Seat
  offsetMs: number
  label?: string | null
  /** Bağlıyken hiçbir şey çizme (draft/maç bandı, §8.39): yeşil nokta bilgi taşımaz, kopukluk taşır. */
  quiet?: boolean
}) {
  const { lobby, seat, offsetMs, label, quiet } = props
  const state = lobby.seats.find((s) => s.seat === seat)
  const other = lobby.seats.find((s) => s.seat !== seat)
  if (!state || (quiet && state.connected)) return null
  // Hükmen sayacı sadece seri başladıysa (Domain: Series.HasStarted) ve rakip bağlıysa işler.
  const started = lobby.games.length > 0 || lobby.draft !== null
  const forfeitAt =
    started && !lobby.winner && state.absentSince && other?.connected
      ? new Date(Date.parse(state.absentSince) + FORFEIT_MS).toISOString()
      : null
  return (
    <span className={`presence${state.connected ? ' on' : ' off'}`}>
      <i className="dot" aria-label={state.connected ? 'Bağlı' : 'Bağlı değil'} />
      {label}
      {!state.connected && <>{label ? ' · ' : ''}Bağlı değil</>}
      {forfeitAt && (
        <>
          {' '}
          · hükmen <Countdown deadline={forfeitAt} offsetMs={offsetMs} /> sn
        </>
      )}
    </span>
  )
}

/** Draft ve maç bandının seri bilgisi (§8.37): renk → koltuk; skor görünür skordan (izlenmemiş maç sayılmaz). */
function seriesHeader(lobby: LobbyState, blue: Seat, score: { winsA: number; winsB: number }, offsetMs: number): SeriesHeader {
  const team = (seat: Seat) => ({
    name: lobby.seats.find((s) => s.seat === seat)?.name ?? null,
    wins: seat === 'A' ? score.winsA : score.winsB,
    presence: <SeatPresence lobby={lobby} seat={seat} offsetMs={offsetMs} quiet />,
  })
  return {
    format: lobby.format,
    fearless: lobby.fearless,
    need: WINS_TO_TAKE[lobby.format],
    teams: { blue: team(blue), red: team(blue === 'A' ? 'B' : 'A') },
  }
}

/** Davet kartı: lobi (/l/) ya da turnuva (/t/) linki, kopyala düğmesi. */
export function Invite({
  code,
  path = 'l',
  title = 'Rakip bekleniyor',
  text = 'Bu linki arkadaşına gönder; açan rakip koltuğa oturur.',
}: {
  code: string
  path?: string
  title?: string
  text?: string
}) {
  const url = `${window.location.origin}/${path}/${code}`
  const [copied, setCopied] = useState(false)
  const input = useRef<HTMLInputElement>(null)

  useEffect(() => {
    if (!copied) return
    const timer = setTimeout(() => setCopied(false), 2000)
    return () => clearTimeout(timer)
  }, [copied])

  // Pano API'si sadece güvenli bağlamda (HTTPS/localhost) var; yoksa ya da reddederse metin seçilir, elle kopyalanır.
  async function copy() {
    try {
      await navigator.clipboard.writeText(url)
      setCopied(true)
    } catch {
      input.current?.select()
    }
  }

  return (
    <div className="card invite">
      <div className="invite-head">
        <span className="pulse" aria-hidden="true" />
        <div>
          <strong>{title}</strong>
          <p className="muted small">{text}</p>
        </div>
      </div>
      <div className="invite-link">
        <input ref={input} readOnly value={url} onFocus={(e) => e.target.select()} aria-label="Davet linki" />
        <button className={copied ? 'copied' : 'primary'} onClick={() => void copy()}>
          {copied ? 'Kopyalandı ✓' : 'Linki kopyala'}
        </button>
      </div>
    </div>
  )
}

// Lobideki oyuncular (hazır ekranının solu, §8.68): ad, bağlantı, bu maçtaki renk, hazır mı. İleride turnuvada
// takım takım.
function LobbyRoster({ lobby, you, offsetMs, title }: { lobby: LobbyState; you: Seat; offsetMs: number; title: string }) {
  const finished = lobby.winner !== null
  const seats: Seat[] = ['A', 'B']
  return (
    <div className="card lobby-roster">
      <h3 className="section-title">
        {title} <span className="muted">{lobby.seats.length} / {seats.length}</span>
      </h3>
      <ul>
        {seats.map((seat) => {
          const state = lobby.seats.find((s) => s.seat === seat)
          const who = seat === you ? 'Sen' : 'Rakip'
          const side: Side | null = finished ? null : lobby.blueTeam === seat ? 'blue' : 'red'
          const ready = lobby.ready.includes(seat)
          return (
            <li key={seat} className={`lobby-row ${side ?? ''}`}>
              <span className="lobby-stripe" aria-hidden="true" />
              <span className="lobby-info">
                <strong>{state?.name ?? who}</strong>
                <small>
                  <SeatPresence lobby={lobby} seat={seat} offsetMs={offsetMs} label={state?.name ? who : null} />
                </small>
              </span>
              {side && <span className={`side-chip ${side}`}>{side === 'blue' ? 'Mavi' : 'Kırmızı'}</span>}
              {!finished && <span className={ready ? 'chip ok' : 'chip'}>{ready ? 'Hazır' : 'Bekliyor'}</span>}
            </li>
          )
        })}
      </ul>
    </div>
  )
}

function SeriesPanel(props: {
  lobby: LobbyState
  you: Seat
  revealed: number
  offsetMs: number
  onWatch: (index: number) => void
  act: ReturnType<typeof useLobbyConnection>['act']
  tournament?: LobbyTournament
}) {
  const { lobby, you, revealed, offsetMs, onWatch, act, tournament } = props
  const [error, setError] = useState<string | null>(null)
  const score = visibleScore(lobby, revealed)
  const iAmReady = lobby.ready.includes(you)
  const finished = lobby.winner !== null
  const side = mySide(lobby, you)

  async function ready() {
    const result = await act('Ready')
    setError(result.ok ? null : result.message)
  }

  return (
    <div className="series">
      {finished && score.winner && (
        <div className={score.winner === you ? 'card series-result win' : 'card series-result loss'}>
          <h2>{score.winner === you ? 'Seriyi kazandın!' : 'Seriyi kaybettin.'}</h2>
          <p className="muted">
            {score.winsA} – {score.winsB}
            {lobby.endReason === 'forfeit' && ' · hükmen'}
          </p>
          {tournament ? (
            <button className="primary" onClick={tournament.onLeave}>
              Turnuvaya dön
            </button>
          ) : (
            <Link className="button primary" to="/">
              Yeni seri aç
            </Link>
          )}
        </div>
      )}
      {finished && !score.winner && (
        <div className="card series-result">
          <p>Seri bitti. Sonucu görmek için maçları izle.</p>
        </div>
      )}

      <div className="series-board">
        <LobbyRoster lobby={lobby} you={you} offsetMs={offsetMs} title={tournament?.title ?? 'Lobi'} />
        <div className="card bracket-card">
          <Bracket
            rounds={bracketRounds(lobby, you, score, tournament)}
            meta={
              tournament?.meta ?? <>
                <span className="chips">
                  <span className="chip accent">{lobby.format.toUpperCase()}</span>
                  {lobby.fearless && <span className="chip accent">Fearless</span>}
                </span>
                <small className="muted">
                  {revealed < lobby.games.length
                    ? 'İzlenmemiş maç var'
                    : `İlk ${WINS_TO_TAKE[lobby.format]} galibiyet seriyi alır`}
                </small>
              </>
            }
          />
        </div>
      </div>

      {!finished && (
        <div className={`card next-game ${side}`}>
          <div>
            <span className="eyebrow">
              {tournament ? `${tournament.title} · ` : ''}
              {lobby.games.length === 0 ? 'İlk maç' : `Maç ${lobby.gameNumber}`}
            </span>
            <h2>
              Bu maçta <b className={side}>{side === 'blue' ? 'mavisin' : 'kırmızısın'}</b>
            </h2>
            <p className="muted small">
              İkiniz de hazır olunca draft başlar. {side === 'blue' ? 'İlk ban ve ilk pick sende.' : 'İlk ban ve ilk pick rakipte.'}
            </p>
          </div>
          <div className="ready-box">
            <button className="primary big" disabled={iAmReady} onClick={ready}>
              {iAmReady ? 'Hazırsın, rakip bekleniyor' : 'Hazırım'}
            </button>
            {lobby.ready.length > 0 && !iAmReady && <span className="chip ok">Rakip hazır</span>}
          </div>
        </div>
      )}
      {error && <p className="error">{error}</p>}

      {lobby.games.length > 0 && (
        <div className="card">
          <h3 className="section-title">Maçlar</h3>
          <ol className="games">
            {lobby.games.map((g, i) => {
              const gameSide: Side = g.blue === you ? 'blue' : 'red'
              const result = i >= revealed ? 'hidden' : g.winner === you ? 'win' : 'loss'
              return (
                <li key={g.match} className="game-row">
                  <span className="game-no">Maç {g.number}</span>
                  <span className={`side-chip ${gameSide}`}>{gameSide === 'blue' ? 'Mavi' : 'Kırmızı'}</span>
                  <span className={`result ${result}`}>
                    {result === 'hidden' ? 'İzlenmedi' : result === 'win' ? 'Kazandın' : 'Kaybettin'}
                  </span>
                  <span className="game-actions">
                    <button onClick={() => onWatch(i)}>{result === 'hidden' ? 'İzle' : 'Tekrar izle'}</button>
                    {/* Paylaşım linki: lobisiz tekrar izleme (token istemez). */}
                    <Link to={`/m/${g.match}`} target="_blank" className="share">
                      Paylaşım linki
                    </Link>
                  </span>
                </li>
              )
            })}
          </ol>
        </div>
      )}
    </div>
  )
}

// Hazır ekranının ağacı: tek seri ya da turnuvanın ağacı; turnuvada bu eşleşmenin kutusu lobinin görünür skoruyla
// (sunucu izlenmemiş maçı da sayar, §8.15) ve bu maçtaki renklerle.
function bracketRounds(
  lobby: LobbyState, you: Seat, score: ReturnType<typeof visibleScore>, tournament?: LobbyTournament,
): BracketRound[] {
  const own = seriesBracket(lobby, you, score)
  if (!tournament) return own
  const mine = own[0].matches[0]
  return tournament.rounds.map((round) => ({
    ...round,
    matches: round.matches.map((m) => (m.current ? { ...mine, need: m.need, note: m.note, current: true } : m)),
  }))
}

// Maçın oynatıcısı: oynanmış maçın belgesi MatchReady'den (elde) ya da GET'ten; oynanmakta olan maçta karar anına kadarki
// belge (MatchProgress) ve karar anında durma.
function GameViewer(props: {
  number: number
  matchId: string | null
  known?: Replay
  live?: LiveReplay | null
  hold?: Hold
  champions: Map<string, Champion>
  you: Seat
  header: SeriesHeader
  onFinished: () => void
  onClose?: () => void
}) {
  const { number, matchId, known, live, hold, champions, you, onFinished, onClose, header } = props
  const { replay, error } = useReplay(matchId, known)
  const tape = replay ?? live ?? null
  // Kart ve başlık satırı yok: harita ekrana sığsın diye oynatıcı sayfanın tamamını kullanır. Seri bilgisi
  // (adlar, seri skoru, bağlantı) oynatıcının skor bandında (§8.37).
  return (
    <div className="viewer" aria-label={`Maç ${number}`}>
      {error && <p className="error">{error}</p>}
      {!tape && !error && <p className="muted">Maç yükleniyor…</p>}
      {tape && (
        <MatchPlayer
          replay={tape}
          champions={champions}
          you={you}
          onFinished={onFinished}
          header={header}
          onClose={onClose}
          hold={replay ? undefined : hold}
        />
      )}
    </div>
  )
}

// Bu maçta oyuncunun rengi (oynanan maçta lobinin mavisi bu maçın mavisi).
function mySideIn(lobby: LobbyState, seat: Seat): Side {
  return lobby.blueTeam === seat ? 'blue' : 'red'
}

// Karar anında durma: oynatma karar anında durur; sunucu bu kararı soruyorsa panel açılır. Sunucu kararı kapatıp
// yenisini sorana kadar (ya da maç bitene kadar) oynatma yine karar anında bekler.
function holdFor(
  tape: LiveReplay,
  live: NonNullable<LobbyState['live']>,
  you: Side,
  offsetMs: number,
  act: (method: 'Decide', option: string) => Promise<ActionResult>,
): Hold {
  const prompt = tape.decision
  const status = live.decision?.index === prompt.index ? live.decision : null
  const sides = new Map([...roster(tape)].map(([id, c]) => [id, c.side]))
  return {
    t: prompt.t,
    render: (state) =>
      status && (
        <DecisionPanel
          key={prompt.index}
          prompt={prompt}
          status={status}
          state={state}
          sides={sides}
          you={you}
          offsetMs={offsetMs}
          choose={(option) => act('Decide', option)}
        />
      ),
  }
}
