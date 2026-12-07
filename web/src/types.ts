export type SensorKind = 'Unknown' | 'Temperature' | 'Rpm' | 'Voltage' | 'Power'

export interface SensorReading {
  id: string
  name: string
  kind: SensorKind
  value: number
  unit: string
  criticalHigh: number | null
  criticalLow: number | null
  sensorNumber: number | null
}

export interface BmcInfo {
  boardName: string
  ipmiAvailable: boolean
  firmware: string | null
  ipmiVersion: string | null
  manufacturerId: string | null
  productId: string | null
  error: string | null
}

export interface FanStatus {
  channel: number
  header: string
  auto: boolean
  dutyPercent: number | null
  targetPercent: number | null
  failsafe: boolean
  reason: string | null
}

export interface StatusDto {
  active: boolean
  error: string | null
  lastTick: string | null
  periodSeconds: number
  fans: FanStatus[]
}

export interface FanWriteResult {
  channel: number
  dutyPercent: number
  completionCode: number
  isSuccess: boolean
}

export interface TemperatureSourceDto {
  sensorName: string
  thresholdC: number
  bandC: number
}

export interface FanConfigDto {
  channel: number
  header: string
  mode: 'Manual' | 'Auto'
  manualPercent: number
  minPercent: number
  rampUpPercentPerSecond: number
  rampDownPercentPerSecond: number
  criticalC: number
  sources: TemperatureSourceDto[]
  capability: FanCapability
  isAuto: boolean
}

export interface SettingsDto {
  periodSeconds: number
  fans: FanConfigDto[]
  /** Узел целиком принадлежит интерфейсу: служба хранит его, не разбирая. */
  ui: Record<string, unknown>
}

export interface UiPrefs {
  dashboardPins?: string[]
}

export type FanCapability = 'Unknown' | 'Controllable' | 'NotControllable' | 'NoFan'

export interface ProbeResult {
  capability: FanCapability
  rpmHigh: number | null
  rpmLow: number | null
  message: string
}

/** Метаданные сенсора из /api/history: подпись серий без опоры на текущий снимок. */
export interface HistorySensor {
  id: string
  name: string
  kind: SensorKind
  unit: string
}

export interface HistorySeries {
  id: string
  /** Пары [timestampMs, value]; пропущенные слоты сетки отсутствуют. */
  points: [number, number][]
}

export interface HistoryResponse {
  from: string
  to: string
  intervalSeconds: number
  sensors: HistorySensor[]
  series: HistorySeries[]
}