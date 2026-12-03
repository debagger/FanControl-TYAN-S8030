<script setup lang="ts">
import { computed } from 'vue'
import type { FanConfigDto, FanStatus, SensorReading } from '../types'
import { baseName, fmt, SERIES_COLORS } from '../lib/format'
import TrendChart from './TrendChart.vue'
import FanPanel from './FanPanel.vue'
import RegulationPanel from './RegulationPanel.vue'

export interface HistoryPoint {
  /** Момент точки, мс эпохи — по нему режется окно времени. */
  t: number
  label: string
  temps: Record<string, number>
}

const props = defineProps<{
  pins: string[]
  sensors: SensorReading[]
  fans: FanStatus[]
  configs: FanConfigDto[]
  rpms: Record<string, number | null>
  manual: Record<number, number>
  capabilities: Record<number, string>
  probing: number | null
  history: HistoryPoint[]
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

/** На графике — только температурные датчики из числа избранных, максимум четыре. */
const chartPins = computed(() =>
  props.pins.filter((name) => byName.value.get(name)?.kind === 'Temperature').slice(0, 4),
)

const chartLabels = computed(() => props.history.map((point) => point.label))

const chartSeries = computed(() =>
  chartPins.value.map((name, index) => ({
    label: name,
    color: SERIES_COLORS[index % SERIES_COLORS.length],
    data: props.history.map((point) => point.temps[name] ?? Number.NaN),
  })),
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
            <h2>Динамика температур · 60 мин</h2>
            <div class="legend">
              <span v-for="series in chartSeries" :key="series.label">
                <i :style="{ background: series.color }"></i>{{ pretty(series.label) }}
              </span>
              <span v-if="!chartSeries.length" class="muted">нет температур в избранном</span>
            </div>
          </header>
          <TrendChart :labels="chartLabels" :series="chartSeries" />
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
