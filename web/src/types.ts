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
  /** The node belongs to the UI entirely: the service stores it without parsing. */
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

/** Sensor metadata from /api/history: series labels without relying on the current snapshot. */
export interface HistorySensor {
  id: string
  name: string
  kind: SensorKind
  unit: string
}

export interface HistorySeries {
  id: string
  /** [timestampMs, value] pairs; missed grid slots are absent. */
  points: [number, number][]
}

export interface HistoryResponse {
  from: string
  to: string
  intervalSeconds: number
  sensors: HistorySensor[]
  series: HistorySeries[]
}

/** BMC event log (SEL) summary from service memory. */
export interface SelInfo {
  version: string
  entryCount: number
  freeSpaceBytes: number
  lastAddTime: string
  lastDeleteTime: string
  bmcTime: string | null
  bmcTimeOffsetSeconds: number | null
  /** Journal cache state in the service: empty / loading / ready / rescanning. */
  cacheState: 'empty' | 'loading' | 'ready' | 'rescanning'
  cachedCount: number
  pollIntervalSeconds: number
}

/** SEL journal entry. Time is the local wall reading of the BMC clock. */
export interface SelEntry {
  recordId: number
  time: string
  /** Entry source: "BMC" (generator 0x20) or a hexadecimal identifier. */
  source: string
  /** A timestamp earlier than the BMC clock was set — the entry time is unreliable. */
  clockNotSet: boolean
  sensor: string
  sensorType: string
  description: string
  rawData: string
}

export interface SelEntries {
  entries: SelEntry[]
  nextRecordId: number
  hasMore: boolean
  /** The journal is still being filled in service memory — some entries may be missing. */
  loading: boolean
  cachedCount: number
}