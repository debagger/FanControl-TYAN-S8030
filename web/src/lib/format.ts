import type { SensorReading } from '../types'

/** Имена датчиков BMC приходят как "CPU_Tctl_Value(1.0.32)" — скобки в интерфейсе лишние. */
export function baseName(name: string): string {
  const cut = name.indexOf('(')
  return (cut < 0 ? name : name.slice(0, cut)).trim()
}

export function fmt(value: number | null | undefined, digits = 0): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  return value.toFixed(digits)
}

/** Устойчивая палитра: серии не должны менять цвет при переупорядочивании. */
export const SERIES_COLORS = ['#4da3ff', '#ff6b6b', '#f0b429', '#3ddc84', '#b197fc', '#ff922b']

export const DEFAULT_PINS = ['CPU_Tctl_Value', 'MB_Air_Inlet', 'SYS_Air_Outlet', 'CPU_FAN']

export interface PinnedSensor {
  name: string
  reading: SensorReading | undefined
}

export function indexByBaseName(sensors: SensorReading[]): Map<string, SensorReading> {
  const map = new Map<string, SensorReading>()
  for (const sensor of sensors) map.set(baseName(sensor.name), sensor)
  return map
}
