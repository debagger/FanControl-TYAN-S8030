<script setup lang="ts">
import { computed } from 'vue'
import type { FanConfigDto, FanStatus, HistorySensor, SensorReading } from '../types'
import { baseName, fmt, SERIES_COLORS } from '../lib/format'
import TrendChart, { type ChartPoint } from './TrendChart.vue'
import FanPanel from './FanPanel.vue'
import RegulationPanel from './RegulationPanel.vue'

const props = defineProps<{
  pins: string[]
  sensors: SensorReading[]
  fans: FanStatus[]
  configs: FanConfigDto[]
  rpms: Record<string, number | null>
  manual: Record<number, number>
  capabilities: Record<number, string>
  probing: number | null
  historySensors: HistorySensor[]
  historySeries: Map<string, [number, number][]>
  historyInterval: number
  /** Начало окна истории из ответа сервера, мс эпохи (0 — ещё не загружено). */
  historyFromMs: number
}>()

const emit = defineEmits<{
  apply: [channel: number, duty: number]
  toggle: [channel: number]
  configure: [channel: number]
  probe: [channel: number]
}>()

const byName = computed(() => {
  const map = new Map<string, SensorReading>()
  for (const sensor of props.sensors) map.set(baseName(sensor.name), sensor)
  return map
})

interface Tile {
  name: string
  value: string
  unit: string
  note: string
}

const tiles = computed<Tile[]>(() =>
  props.pins.map((name) => {
    const sensor = byName.value.get(name)
    if (!sensor) return { name, value: '—', unit: '', note: 'датчик недоступен' }

    const digits = sensor.kind === 'Voltage' ? 2 : sensor.kind === 'Power' ? 0 : sensor.kind === 'Rpm' ? 0 : 1
    const note =
      sensor.criticalHigh !== null && sensor.kind === 'Temperature'
        ? `порог ${fmt(sensor.criticalHigh, 0)} °C`
        : sensor.kind === 'Rpm'
          ? 'об/мин'
          : sensor.kind === 'Voltage'
            ? 'напряжение'
            : 'мощность'

    return { name, value: fmt(sensor.value, digits), unit: sensor.unit, note }
  }),
)

const columns = computed(() => Math.min(8, Math.max(3, tiles.value.length)))

/** Подписи в интерфейсе читаемее без служебных суффиксов BMC. */
function pretty(name: string): string {
  return name.replace(/_Value$/, '').replace(/_/g, ' ')
}

/** Имя пина (baseName) -> id сенсора в метаданных истории. */
const historyIdByPin = computed(() => {
  const map = new Map<string, string>()
  for (const sensor of props.historySensors) map.set(baseName(sensor.name), sensor.id)
  return map
})

/** На графике — все температурные датчики из числа избранных: тихого отсечения нет,
 *  набор на графике полностью управляется звёздочками в «Подробно». При числе серий
 *  больше длины палитры цвета чередуются; легенда различает серии по имени. */
const chartPins = computed(() =>
  props.pins.filter((name) => byName.value.get(name)?.kind === 'Temperature'),
)

/**
 * Плотная сетка зерна: слоты — только кратные зерну моменты (границы ответа
 * используются лишь как граница окна, выровненная по зерну), пропущенные
 * слоты — null: на них spanGaps: false рисует разрыв.
 * Сетка обрывается на последнем закрытом бакете: API отдаёт только закрытые,
 * поэтому слот открытого бакета всегда null, и живая точка за ним осталась бы
 * изолированной и не отрисовалась.
 */
function gridPoints(points: [number, number][]): ChartPoint[] {
  if (points.length === 0) return []

  const stepMs = Math.max(1, props.historyInterval) * 1000
  const fromMs = props.historyFromMs > 0 ? props.historyFromMs : points[0][0]
  const first = Math.ceil(fromMs / stepMs) * stepMs
  const last = Math.floor(points[points.length - 1][0] / stepMs) * stepMs

  const byTs = new Map(points)
  const result: ChartPoint[] = []
  for (let ts = first; ts <= last; ts += stepMs) {
    result.push({ x: ts, y: byTs.get(ts) ?? null })
  }
  return result
}

const chartSeries = computed(() =>
  chartPins.value.map((name, index) => {
    const id = historyIdByPin.value.get(name)
    const grid = gridPoints(id ? props.historySeries.get(id) ?? [] : [])

    // Живая точка из текущего снимка продлевает линию до текущего момента:
    // при закрытии бакета служба отдаст среднее — небольшой «подскок» корректен
    // и неотличим от шума.
    const live = byName.value.get(name)?.value
    if (live !== undefined && Number.isFinite(live)) {
      grid.push({ x: Date.now(), y: live })
    }

    return {
      label: name,
      color: SERIES_COLORS[index % SERIES_COLORS.length],
      points: grid,
    }
  }),
)

/** Самые горячие датчики относительно своих порогов — то, что требует внимания первым. */
const hottest = computed(() =>
  props.sensors
    .filter((sensor) => sensor.kind === 'Temperature' && sensor.value > 0)
    .map((sensor) => {
      const ratio = sensor.criticalHigh ? sensor.value / sensor.criticalHigh : 0.5
      return {
        id: sensor.id,
        name: pretty(baseName(sensor.name)),
        value: sensor.value.toFixed(1),
        percent: Math.max(3, Math.min(100, Math.round(ratio * 100))),
        tone: ratio >= 0.9 ? 'var(--danger)' : ratio >= 0.75 ? 'var(--warn)' : 'var(--accent)',
      }
    })
    .sort((a, b) => b.percent - a.percent)
    .slice(0, 9),
)
</script>

<template>
  <div class="view view-dashboard">
    <section
      class="kpis"
      :style="{
        gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))`,
        maxWidth: `${columns * 312}px`,
      }"
    >
      <article v-for="tile in tiles" :key="tile.name" class="kpi">
        <span class="kpi-label">{{ pretty(tile.name) }}</span>
        <span class="kpi-value mono">{{ tile.value }}<small>{{ tile.unit }}</small></span>
        <span class="kpi-note">{{ tile.note }}</span>
      </article>
    </section>

    <main class="layout">
      <section class="column">
        <article class="panel panel-chart">
          <header class="panel-head">
            <h2>Динамика температур · 24 ч</h2>
            <div class="legend">
              <span v-for="series in chartSeries" :key="series.label">
                <i :style="{ background: series.color }"></i>{{ pretty(series.label) }}
              </span>
              <span v-if="!chartSeries.length" class="muted">нет температур в избранном</span>
            </div>
          </header>
          <TrendChart :series="chartSeries" />
        </article>

        <FanPanel
          :fans="fans"
          :rpms="rpms"
          :manual="manual"
          :capabilities="capabilities"
          :probing="probing"
          @probe="(channel) => emit('probe', channel)"
          @apply="(channel, duty) => emit('apply', channel, duty)"
          @toggle="(channel) => emit('toggle', channel)"
          @configure="(channel) => emit('configure', channel)"
        />
      </section>

      <section class="column">
        <RegulationPanel
          :fans="fans"
          :configs="configs"
          :sensors="sensors"
          :rpms="rpms"
          @configure="(channel) => emit('configure', channel)"
        />

        <article class="panel panel-hot">
          <header class="panel-head">
            <h2>Самые горячие</h2>
            <span class="panel-note">доля от порога</span>
          </header>
          <div class="sensor-grid">
            <div v-for="row in hottest" :key="row.id" class="hot-row">
              <span class="sensor-name" :title="row.name">{{ row.name }}</span>
              <span class="sensor-bar"><i :style="{ width: row.percent + '%', background: row.tone }"></i></span>
              <span class="sensor-value mono">{{ row.value }}<small>°C</small></span>
            </div>
          </div>
        </article>
      </section>
    </main>
  </div>
</template>
