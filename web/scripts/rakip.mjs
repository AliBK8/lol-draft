// Geliştirme rakibi (DESIGN.md §8.18): tek başına test için otomatik oynayan ikinci oyuncu. Gerçek bir istemci gibi
// gateway'den geçer (REST + SignalR, token, rate limit); sunucuya özel bir şey eklemez. Oyunun parçası değil.
//
//   npm run rakip -- <davet linki ya da kod>     lobiye katılır (B koltuğu) ve oynar
//   npm run rakip -- --yeni bo3 [--fearless]     lobi açar (A koltuğu), linki yazar, rakibi bekler ve oynar
//   npm run rakip -- --turnuva <turnuva linki>    turnuvaya katılır, sırası gelen her maçı oynar (§8.69)
//   npm run rakip -- --yeni-turnuva bo1 --final bo3   turnuva açar, linki yazar
//   --gateway http://localhost:5000              (varsayılan)
//
// Oyun tarzı: hazır der; ban'da havuzdan rastgele; pick'te sıradaki yuvanın (1. pick top, 2. orman…) rolündeki
// rastgele bir şampiyon, yoksa herhangi biri; swap'ta dizilimi olduğu gibi kilitler; planda uyumlu bir plan seçer.
// Seri bitince çıkar (turnuvada: elenince ya da turnuva bitince).
import * as signalR from '@microsoft/signalr'

const ROLES = ['top', 'jungle', 'mid', 'bot', 'support']
const ORDER = [
  ...['blue', 'red', 'blue', 'red', 'blue', 'red'].map((side) => ({ side, kind: 'ban' })),
  ...['blue', 'red', 'red', 'blue', 'blue', 'red'].map((side) => ({ side, kind: 'pick' })),
  ...['red', 'blue', 'red', 'blue'].map((side) => ({ side, kind: 'ban' })),
  ...['red', 'blue', 'blue', 'red'].map((side) => ({ side, kind: 'pick' })),
]

const args = process.argv.slice(2)
const option = (name) => {
  const i = args.indexOf(name)
  return i >= 0 ? args[i + 1] : undefined
}
const gateway = option('--gateway') ?? 'http://localhost:5000'
const delayMs = Number(option('--gecikme') ?? 700) // insan gibi: hamleler arası bekleme (hub limiti sn'de 5)

async function http(path, init) {
  const response = await fetch(`${gateway}${path}`, init)
  const body = await response.json().catch(() => null)
  if (!response.ok) throw new Error(`${path}: ${response.status} ${body?.error ?? ''} ${body?.message ?? ''}`)
  return body
}

const { champions } = await http('/api/champions')

if (args.includes('--turnuva') || args.includes('--yeni-turnuva')) {
  await playTournament()
  process.exit(0)
}

let ticket
if (args.includes('--yeni')) {
  const format = option('--yeni') ?? 'bo3'
  ticket = await http('/api/lobbies', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ format, fearless: args.includes('--fearless') }),
  })
  console.log(`Lobi açıldı (${format}). Davet linki: http://localhost:5173/l/${ticket.code}`)
} else {
  // Kod linkin /l/ yolundan; yoksa tek başına verilmiş 22 karakter. (Adres de uzun bir kelime içerebilir:
  // "attitudes-participating.trycloudflare.com" gibi, o yüzden önce /l/ aranır.)
  const code = args.map((a) => a.match(/\/l\/([A-Za-z0-9_-]{22})/)?.[1] ?? a.match(/^[A-Za-z0-9_-]{22}$/)?.[0]).find(Boolean)
  if (!code) {
    console.error('Kullanım: npm run rakip -- <davet linki>  |  npm run rakip -- --yeni bo3')
    process.exit(2)
  }
  ticket = await http(`/api/lobbies/${code}/join`, { method: 'POST' })
}
await playLobby(ticket)
process.exit(0)

// Turnuva (§8.69): katıl (ya da aç), ağacı 2 sn'de bir sor; sırası gelen eşleşmenin lobisine gir ve oyna. Elenince ya da
// turnuva bitince çıkar.
async function playTournament() {
  let me
  if (args.includes('--yeni-turnuva')) {
    const [semifinal = 'bo1', final = 'bo3'] = [option('--yeni-turnuva'), option('--final')]
    me = await http('/api/tournaments', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ semifinal, final, fearless: args.includes('--fearless') }),
    })
    console.log(`Turnuva açıldı (yarı final ${semifinal}, final ${final}). Link: http://localhost:5173/t/${me.code}`)
  } else {
    const code = args.map((a) => a.match(/\/t\/([A-Za-z0-9_-]{22})/)?.[1] ?? a.match(/^[A-Za-z0-9_-]{22}$/)?.[0]).find(Boolean)
    if (!code) {
      console.error('Kullanım: npm run rakip -- --turnuva <turnuva linki>  |  npm run rakip -- --yeni-turnuva bo1 --final bo3')
      process.exit(2)
    }
    me = await http(`/api/tournaments/${code}/join`, { method: 'POST' })
  }
  const label = `T${me.seat} `
  console.log(`[rakip ${label}] turnuva koltuğu ${me.seat}`)

  const played = new Set()
  for (;;) {
    const state = await http(`/api/tournaments/${me.code}`)
    if (state.finished) {
      console.log(`[rakip ${label}] turnuva bitti: şampiyon ${state.champion ?? 'yok'}${state.champion === me.seat ? ' (ben)' : ''}`)
      return
    }
    const mine = state.pairings.map((p, i) => ({ ...p, i })).filter((p) => p.seatA === me.seat || p.seatB === me.seat)
    if (mine.some((p) => p.void || (p.winner !== null && p.winner !== me.seat))) {
      console.log(`[rakip ${label}] elendim`)
      return
    }
    const next = mine.find((p) => p.opened && !played.has(p.i))
    if (next) {
      const ticket = await http(`/api/tournaments/${me.code}/enter`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ key: me.key, pairing: next.i }),
      })
      console.log(`[rakip ${label}] ${next.round === 'final' ? 'final' : 'yarı final'} lobisine girdim`)
      await playLobby(ticket, label)
      played.add(next.i)
    }
    await new Promise((resolve) => setTimeout(resolve, 2000))
  }
}

// Bir lobiyi seri bitene (ya da lobi kapanana) kadar oynar; kazanan koltuğu (A/B) ya da null döner.
async function playLobby(ticket, label = '') {
  let finish
  const done$ = new Promise((resolve) => (finish = resolve))
  const seat = ticket.seat
  const log = (text) => console.log(`[rakip ${label}${seat}] ${text}`)
  log(`koltuk ${seat}`)

  const random = (list) => list[Math.floor(Math.random() * list.length)]

  const connection = new signalR.HubConnectionBuilder()
    .withUrl(`${gateway}/hubs/draft`, { accessTokenFactory: () => ticket.token })
    .withAutomaticReconnect()
    .configureLogging(signalR.LogLevel.Warning)
    .build()

  let latest = null
  const done = new Set() // aynı hamleyi iki kez göndermemek için: "maç:adım" anahtarları
  let busy = false

  async function act(key, method, ...rest) {
    if (done.has(key)) return
    done.add(key)
    busy = true
    await new Promise((resolve) => setTimeout(resolve, delayMs))
    try {
      const result = await connection.invoke(method, ...rest, crypto.randomUUID())
      if (!result.ok) log(`${method} reddedildi: ${result.error} (${result.message})`)
    } finally {
      busy = false
      if (latest) void decide(latest) // beklerken gelen durum
    }
  }

  async function decide(state) {
    if (busy) return
    if (state.winner) {
      log(`seri bitti: kazanan ${state.winner}${state.endReason === 'forfeit' ? ' (hükmen)' : ''}, skor A ${state.winsA} - ${state.winsB} B`)
      await connection.stop()
      finish(state.winner)
      return
    }
    if (!state.isFull) return

    const game = state.gameNumber
    const side = state.blueTeam === seat ? 'blue' : 'red'
    const draft = state.draft

    // Maç oynanıyor (DESIGN.md §4.10 ②): karar anında yazı-tura (ejder: savaş / takas, geç oyun: split / grup, savaş
    // sonrası: kovala / kule, ace: bitir / reset); maç sürerken başka hamle yok. Tek taraflı kararda (§8.64) seçmeyen
    // taraf sunucuda baştan "seçti": bot onu atlar.
    if (state.live) {
      const decision = state.live.decision
      const chosen = decision && (side === 'blue' ? decision.blueChosen : decision.redChosen)
      if (decision && !chosen) {
        const options = {
          dragon: ['fight', 'trade'],
          lateGame: ['split', 'group'],
          chase: ['chase', 'push'],
          ace: ['finish', 'reset'],
        }[decision.kind]
        const option = options[Math.floor(Math.random() * 2)]
        await act(`${game}:decision:${decision.index}`, 'Decide', option)
        log(`maç ${game}: karar ${decision.index + 1} (${decision.kind}) → ${option}`)
      }
      return
    }

    if (!draft) {
      if (!state.ready.includes(seat)) await act(`${game}:ready`, 'Ready')
      return
    }

    if (draft.phase === 'swap') {
      const locked = side === 'blue' ? draft.blueLocked : draft.redLocked
      if (!locked) await act(`${game}:lock`, 'LockLineup')
      return
    }

    // Oyun planı (DESIGN.md §4.10): uyumlu planlardan biri, yoksa rastgele bir plan.
    if (draft.phase === 'plan') {
      const chosen = side === 'blue' ? draft.bluePlanChosen : draft.redPlanChosen
      if (chosen) return
      const fits = (side === 'blue' ? draft.bluePlanFits : draft.redPlanFits) ?? {}
      const good = Object.keys(fits).filter((p) => fits[p] === 'good')
      const all = Object.keys(fits).length ? Object.keys(fits) : ['balanced']
      const options = good.length ? good : all
      const plan = options[Math.floor(Math.random() * options.length)]
      await act(`${game}:plan`, 'ChoosePlan', plan)
      log(`maç ${game}: plan ${plan}`)
      return
    }

    if (draft.turn !== side || !draft.step) return
    const step = draft.actions.length
    const taken = new Set([...draft.actions.map((a) => a.champion).filter(Boolean), ...draft.fearlessLocks])
    const free = champions.filter((c) => !taken.has(c.id))

    if (draft.step === 'ban') {
      await act(`${game}:${step}`, 'Ban', random(free).id)
      return
    }
    // Kaçıncı pick'im: o yuvanın rolünden seç (pick sırası = yuva sırası).
    const myPicks = ORDER.slice(0, step).filter((s) => s.side === side && s.kind === 'pick').length
    const role = ROLES[myPicks]
    const pick = random(free.filter((c) => c.roles.includes(role))) ?? random(free)
    await act(`${game}:${step}`, 'Pick', pick.id)
  }

  connection.on('LobbyUpdated', (state) => {
    if (latest && state.revision <= latest.revision) return // eski durum (§8.12)
    if (!latest || latest.draft?.phase !== state.draft?.phase) {
      log(state.draft ? `maç ${state.gameNumber}: ${state.draft.phase}` : state.live ? `maç ${state.gameNumber}: oynanıyor` : state.isFull ? 'lobide' : 'rakip bekleniyor')
    }
    latest = state
    void decide(state)
  })
  // Karar anına kadarki belge (§4.10 ②): bot izlemez, kararı lobi durumundan verir.
  connection.on('MatchProgress', () => {})
  connection.on('MatchReady', (match) => log(`maç ${match.gameNumber} oynandı → ${gateway.replace(/:\d+$/, ':5173')}/m/${match.id}`))
  connection.on('LobbyClosed', () => {
    log('lobi kapandı')
    finish(null)
  })

  await connection.start()
  log('bağlandı')
  return done$
}
