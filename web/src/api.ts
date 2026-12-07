import type {
  BmcInfo,
  FanWriteResult,
  HistoryResponse,
  ProbeResult,
  SelEntries,
  SelInfo,
  SensorReading,
  SettingsDto,
  StatusDto,
} from './types'

async function getJson<T>(url: string): Promise<T> {
  const response = await fetch(url)
  if (!response.ok) {
    throw new Error(`${url} -> HTTP ${response.status}`)
  }
  return (await response.json()) as T
}

export const api = {
  info: () => getJson<BmcInfo>('/api/info'),
  sensors: () => getJson<SensorReading[]>('/api/sensors'),
  status: () => getJson<StatusDto>('/api/status'),
  settings: () => getJson<SettingsDto>('/api/settings'),

  /**
   * История показаний. Первый запрос (seed) — без фильтра sensors: нужны метаданные
   * id↔name; все последующие — по id закреплённых сенсоров.
   */
  history(params: { from?: string; to?: string; interval?: number; sensors?: string[] }): Promise<HistoryResponse> {
    const query = new URLSearchParams()
    if (params.from) query.set('from', params.from)
    if (params.to) query.set('to', params.to)
    if (params.interval) query.set('interval', String(params.interval))
    if (params.sensors && params.sensors.length) query.set('sensors', params.sensors.join(','))
    const qs = query.toString()
    return getJson<HistoryResponse>(`/api/history${qs ? `?${qs}` : ''}`)
  },

  selInfo: () => getJson<SelInfo>('/api/sel/info'),

  /** Записи журнала SEL из памяти службы; limit — максимум записей в ответе. */
  selEntries: (limit?: number): Promise<SelEntries> => {
    const query = new URLSearchParams()
    if (limit) query.set('limit', String(limit))
    const qs = query.toString()
    return getJson<SelEntries>(`/api/sel/entries${qs ? `?${qs}` : ''}`)
  },

  async saveSettings(settings: SettingsDto): Promise<SettingsDto> {
    const response = await fetch('/api/settings', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(settings),
    })
    if (!response.ok) {
      const detail = await response.text()
      throw new Error(detail || `HTTP ${response.status}`)
    }
    return (await response.json()) as SettingsDto
  },

  async probe(channel: number): Promise<ProbeResult> {
    const response = await fetch(`/api/channels/${channel}/probe`, { method: 'POST' })
    if (!response.ok) {
      const detail = await response.text()
      throw new Error(detail || `HTTP ${response.status}`)
    }
    return (await response.json()) as ProbeResult
  },

  async setDuty(channel: number, duty: number): Promise<FanWriteResult> {
    const response = await fetch(`/api/fans/${channel}?duty=${duty}`, { method: 'POST' })
    if (!response.ok) {
      // Сервер объясняет отказ текстом (например, канал под авторегулированием).
      const detail = await response.text()
      throw new Error(detail || `HTTP ${response.status}`)
    }
    return (await response.json()) as FanWriteResult
  },
}
