import type { BmcInfo, BoardProfile, FanWriteResult, SensorReading } from './types'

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
  profile: () => getJson<BoardProfile>('/api/profile'),

  async setDuty(channel: number, duty: number): Promise<FanWriteResult> {
    const response = await fetch(`/api/fans/${channel}?duty=${duty}`, { method: 'POST' })
    if (!response.ok) {
      throw new Error(`setDuty(${channel}) -> HTTP ${response.status}`)
    }
    return (await response.json()) as FanWriteResult
  },
}
