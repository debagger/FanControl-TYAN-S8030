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

export interface FanChannel {
  channel: number
  header: string
  controllable: boolean
  rpmSensorName: string | null
  notes: string | null
}

export interface BoardProfile {
  boardName: string
  channels: FanChannel[]
}

export interface FanWriteResult {
  channel: number
  dutyPercent: number
  completionCode: number
  isSuccess: boolean
}
