<script setup lang="ts">
import { computed } from 'vue'
import type { FanConfigDto, FanStatus, HistorySensor, SensorReading } from '../types'
import { baseName, fmt, SERIES_COLORS } from '../lib/format'
import { t } from '../lib/i18n'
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
  /** Start of the history window from the server response, epoch ms (0 — not loaded yet). */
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
    if (!sensor) return { name, value: '—', unit: '', note: t('dash.sensorMissing') }

    const digits = sensor.kind === 'Voltage' ? 2 : sensor.kind === 'Power' ? 0 : sensor.kind === 'Rpm' ? 0 : 1
    const note =
      sensor.criticalHigh !== null && sensor.kind === 'Temperature'
        ? t('dash.note.threshold', { value: fmt(sensor.criticalHigh, 0) })
        : sensor.kind === 'Rpm'
          ? t('dash.note.rpm')
          : sensor.kind === 'Voltage'
            ? t('dash.note.voltage')
            : t('dash.note.power')

    return { name, value: fmt(sensor.value, digits), unit: sensor.unit, note }
  }),
)

const columns = computed(() => Math.min(8, Math.max(3, tiles.value.length)))

/** Labels read better without the BMC service suffixes. */
function pretty(name: string): string {
  return name.replace(/_Value$/, '').replace(/_/g, ' ')
}

/** Pin name (baseName) -> sensor id in the history metadata. */
const historyIdByPin = computed(() => {
  const map = new Map<string, string>()
  for (const sensor of props.historySensors) map.set(baseName(sensor.name), sensor.id)
  return map
})

/**
 * The chart shows all temperature sensors among the pinned ones: there is no silent cutoff,
 * the set on the chart is fully controlled by the stars in "Details". When the series count
 * exceeds the palette length the colors repeat; the legend distinguishes series by name.
 */
const chartPins = computed(() =>
  props.pins.filter((name) => byName.value.get(name)?.kind === 'Temperature'),
)

/**
 * Dense grid at the grain: slots are only grain-aligned moments (the response bounds
 * are used merely as the window bound, aligned to the grain), missed
 * slots are null: on them spanGaps: false draws a gap.
 * The grid stops at the last closed bucket: the API returns only closed ones,
 * so the open bucket's slot is always null, and the live point after it would
 * remain isolated and not be drawn.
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

    // The live point from the current snapshot extends the line to the present moment:
    // when a bucket closes the service returns the mean — a small "jump" is correct
    // and indistinguishable from noise.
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

/** Hottest sensors relative to their own thresholds — what deserves attention first. */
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
            <h2>{{ t('dash.chartTitle') }}</h2>
            <div class="legend">
              <span v-for="series in chartSeries" :key="series.label">
                <i :style="{ background: series.color }"></i>{{ pretty(series.label) }}
              </span>
              <span v-if="!chartSeries.length" class="muted">{{ t('dash.noTemps') }}</span>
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
            <h2>{{ t('dash.hottest') }}</h2>
            <span class="panel-note">{{ t('dash.hottestNote') }}</span>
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