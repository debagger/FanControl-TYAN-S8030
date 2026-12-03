import type { BmcInfo, FanWriteResult, ProbeResult, SensorReading, SettingsDto, StatusDto } from './types'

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
