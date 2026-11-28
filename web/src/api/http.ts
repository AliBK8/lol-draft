import type { ApiErrorBody, Champion, Format, LobbyResponse, Ticket, TournamentState, TournamentTicket } from './types'

/**
 * Sunucunun iş hatası (gövde: { error, message }) ya da ağ/HTTP hatası. `code` istemcinin dallandığı değer
 * (ör. lobby_full, lobby_not_found); `message` kullanıcıya gösterilebilir Türkçe metin.
 */
export class ApiError extends Error {
  readonly code: string
  readonly status: number

  constructor(code: string, message: string, status: number) {
    super(message)
    this.code = code
    this.status = status
  }
}

/** Cevabı çözer; başarısızsa ApiError. Gövde sözleşmeye uymuyorsa (ör. gateway'in 429'u) durum koduna göre metin. */
export async function readJson<T>(response: Response): Promise<T> {
  if (response.ok) return (await response.json()) as T

  const body = (await response.json().catch(() => null)) as Partial<ApiErrorBody> | null
  if (body?.error && body.message) throw new ApiError(body.error, body.message, response.status)
  throw new ApiError(`http_${response.status}`, fallbackMessage(response.status), response.status)
}

function fallbackMessage(status: number): string {
  if (status === 429) return 'Çok fazla istek. Biraz bekleyip tekrar dene.'
  if (status === 401) return 'Oturumun geçersiz ya da süresi dolmuş.'
  if (status >= 500) return 'Sunucuya ulaşılamadı. Biraz sonra tekrar dene.'
  return 'Beklenmeyen bir hata oldu.'
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response
  try {
    response = await fetch(path, init)
  } catch {
    throw new ApiError('network', 'Sunucuya ulaşılamadı. Bağlantını kontrol et.', 0)
  }
  return readJson<T>(response)
}

export const api = {
  // Takım adı isteğe bağlı: boşsa sunucu adsız oturtur; kurala uymazsa invalid_team_name.
  createLobby: (format: Format, fearless: boolean, name: string) =>
    request<Ticket>('/api/lobbies', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ format, fearless, name }),
    }),

  joinLobby: (code: string, name: string) =>
    request<Ticket>(`/api/lobbies/${encodeURIComponent(code)}/join`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name }),
    }),

  // Token yok, koltuk anahtarı var: aynı koltuğu geri al (§8.24). Anahtar gövdede (URL'de olsa loglara düşerdi).
  rejoinLobby: (code: string, rejoinToken: string) =>
    request<Ticket>(`/api/lobbies/${encodeURIComponent(code)}/rejoin`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ rejoinToken }),
    }),

  getLobby: (code: string, token: string) =>
    request<LobbyResponse>(`/api/lobbies/${encodeURIComponent(code)}`, {
      headers: { Authorization: `Bearer ${token}` },
    }),

  // Turnuva (§8.69): açma, katılma, durum (herkese açık, kodla), maça girme (koltuk anahtarıyla; lobi bileti döner).
  createTournament: (semifinal: Format, final: Format, fearless: boolean, name: string) =>
    request<TournamentTicket>('/api/tournaments', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ semifinal, final, fearless, name }),
    }),

  joinTournament: (code: string, name: string) =>
    request<TournamentTicket>(`/api/tournaments/${encodeURIComponent(code)}/join`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name }),
    }),

  getTournament: (code: string) => request<TournamentState>(`/api/tournaments/${encodeURIComponent(code)}`),

  // Eşleşme sırası: oyuncunun içinde olduğu eşleşme (yarı finalinin son maçını izlerken final açılırsa yarı finalde kalır).
  enterTournament: (code: string, key: string, pairing: number) =>
    request<Ticket>(`/api/tournaments/${encodeURIComponent(code)}/enter`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ key, pairing }),
    }),

  getChampions: () => request<{ champions: Champion[] }>('/api/champions').then((r) => r.champions),
}
