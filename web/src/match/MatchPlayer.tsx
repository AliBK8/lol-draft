import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import type { Champion, Seat, Side } from '../api/types'
import { AnnounceBanner } from './AnnounceBanner'
import { EventLog } from './EventLog'
import { announcementAt, BANNER_SECONDS, timelineMarkers } from './highlights'
import { MapView } from './MapView'
import { MatchReport } from './MatchReport'
import { scoreboard } from './scoreboard'
import type { SeriesHeader } from '../live/seriesHeader'
import { ScoreBand, TeamRoster } from './ScoreBand'
import { Scrubber } from './Scrubber'
import { poseAt, type Pose } from './tracks'
import { endTime, GAME_SECONDS_PER_SECOND, roster, stateAt, type MatchState } from './timeline'
import type { LiveReplay, MatchEvent, Replay } from './types'

/** Haritanın altındaki şeritte görünen son olay sayısı (§8.39). */
const TICKER_SIZE = 3

/**
 * Karar anında durma (DESIGN.md §4.10 ②): oynatma t'de durur, oraya varınca render'ın çizdiği panel haritanın üstünde.
 * Maç sürerken belge karar anına kadardır (LiveReplay); kararlar verilince yeni belge gelir, oynatma kaldığı yerden sürer.
 */
export interface Hold {
  t: number
  render: (state: MatchState) => ReactNode
}

interface Props {
  /** Bitmiş maç ya da (karar beklerken) karar anına kadarki kısmı. */
  replay: Replay | LiveReplay
  champions: Map<string, Champion>
  /** Oyuncunun koltuğu (lobide); paylaşım sayfasında yok. */
  you?: Seat
  /** Oynatma sona ulaşınca bir kez (izlendi → skor açılır, §8.15). */
  onFinished?: () => void
  /** Seri bilgisi (adlar, seri skoru, bağlantı; lobide). Paylaşım sayfasında yok, renk adları yazılır. */
  header?: SeriesHeader
  /** Lobide oynatıcıyı kapatır (zaman çizelgesinin sağında). */
  onClose?: () => void
  /** Maç bir karar anında bekliyor: oynatma orada durur. */
  hold?: Hold
}

// Maç oynatıcısı (DESIGN.md §7, §8.19): tek değişken oyun saati T; her karede T ilerler, ekran stateAt(T)'den çizilir.
// Duraklat / hız / sona atla yok (kullanıcı, 2026-11-24): maç hep 1x akar, bitince durur; zaman çizelgesinden
// geri sarılınca kendiliğinden yeniden akar. Atlamak isteyen çizelgeyi kullanır.
export function MatchPlayer(props: Props) {
  // Sürüm 1 (iz yok, konumlu simülasyondan önce): harita oynatılmaz, sadece karne (DESIGN.md §17.11 S2).
  if (!props.replay.tracks) return <OldReplay {...props} />
  return <Player {...props} />
}

function OldReplay({ replay, champions, you }: Props) {
  return (
    <div className="player">
      <p className="muted">Bu maç oyunun eski bir sürümünde oynandı; harita artık oynatılamıyor, sadece karnesi var.</p>
      {'report' in replay && <MatchReport replay={replay} champions={champions} you={you} />}
    </div>
  )
}

function Player({ replay, champions, you, onFinished, header, onClose, hold }: Props) {
  // Karar bekliyorsa oynatmanın sonu karar anı; maç bitmiş sayılmaz (karne yok, skor açılmaz).
  const holdT = hold?.t
  const end = useMemo(() => holdT ?? endTime(replay), [replay, holdT])
  const players = useMemo(() => roster(replay), [replay])
  const [t, setT] = useState(0)
  const [showMath, setShowMath] = useState(false)
  const finishedRef = useRef(false)

  const state = useMemo(() => stateAt(replay, t), [replay, t])
  const finished = holdT === undefined && state.finished
  const atEnd = t >= end

  // Oynatma döngüsü: gerçek geçen süre × 20 oyun sn; sona (ya da karar anına) varmadıysa döner. Sekme arkadayken
  // tarayıcı kareyi durdurur; dönünce büyük sıçrama olmasın diye kare başına en fazla 0,1 sn sayılır.
  useEffect(() => {
    if (atEnd) return
    let last: number | null = null
    let frame = requestAnimationFrame(function tick(now) {
      const dt = last === null ? 0 : Math.min(0.1, (now - last) / 1000)
      last = now
      setT((current) => Math.min(end, current + dt * GAME_SECONDS_PER_SECOND))
      frame = requestAnimationFrame(tick)
    })
    return () => cancelAnimationFrame(frame)
  }, [atEnd, end])

  useEffect(() => {
    if (finished && !finishedRef.current) {
      finishedRef.current = true
      onFinished?.()
    }
  }, [finished, onFinished])

  // Yerler motorun izinden (tracks.ts, DESIGN.md §17.8): her karede T'nin noktası okunur, ekran tahmin etmez.
  const tracks = replay.tracks!
  const placements = useMemo(() => {
    const map = new Map<string, { side: Side; placement: Pose }>()
    for (const [id, c] of players) {
      const track = tracks[id]
      if (track) map.set(id, { side: c.side, placement: poseAt(track, t, c.side, c.slot, state.dead.has(id)) })
    }
    return map
  }, [players, tracks, t, state])

  // Skor bandı ve kadrolar her karede T'den (scoreboard.ts); log kartlarının anahtarı olayın belgedeki sırası.
  const board = useMemo(() => scoreboard(replay, state), [replay, state])
  const order = useMemo(() => new Map<MatchEvent, number>(replay.events.map((e, i) => [e, i])), [replay])
  const youSide: Side | null = you ? (replay.blueTeam === you ? 'blue' : 'red') : null

  // Büyük an bandı: son ~2 gerçek saniyenin (kaç oyun saniyesiyse) en yeni büyük anı (highlights.ts).
  const announcement = useMemo(
    () => announcementAt(replay.events, t, BANNER_SECONDS * GAME_SECONDS_PER_SECOND),
    [replay, t],
  )
  const markers = useMemo(() => timelineMarkers(replay.events, end), [replay, end])
  // Son olaylar şeridi (§8.39): log yeniden eskiye; şeritte eskiden yeniye (en yenisi altta, kayarak gelir).
  const ticker = useMemo(() => state.log.slice(0, TICKER_SIZE).reverse(), [state.log])

  return (
    <div className="player">
      <ScoreBand board={board} t={t} you={youSide} header={header} />

      {/* Izgara: kadrolar haritanın tam boyunda (üst ve alt kenar hizalı); son olaylar haritanın altında. */}
      <div className="player-main">
        <TeamRoster lines={board.champions.filter((c) => c.side === 'blue')} side="blue" champions={champions} />
        <div className="map-stage">
          <MapView state={state} events={replay.events} placements={placements} champions={champions} />
          {announcement && <AnnounceBanner key={announcement.index} announcement={announcement} />}
          {hold && atEnd && hold.render(state)}
        </div>
        <TeamRoster lines={board.champions.filter((c) => c.side === 'red')} side="red" champions={champions} />
        <div className="ticker" aria-live="polite">
          <EventLog log={ticker} order={order} champions={champions} showMath={false} />
        </div>
      </div>

      <div className="timeline-row">
        <Scrubber t={t} end={end} markers={markers} onSeek={setT} />
        {onClose && (
          <button className="close" onClick={onClose}>
            Kapat
          </button>
        )}
      </div>

      {finished && 'report' in replay && <MatchReport replay={replay} champions={champions} you={you} />}

      <section className="full-log" aria-label="Maçın tüm olayları">
        <label className="check small">
          <input type="checkbox" checked={showMath} onChange={(e) => setShowMath(e.target.checked)} />
          Matematiği göster
        </label>
        <EventLog log={state.log} order={order} champions={champions} showMath={showMath} />
      </section>
    </div>
  )
}
