<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  Chart,
  CategoryScale,
  Filler,
  Legend,
  LineController,
  LineElement,
  LinearScale,
  PointElement,
  Tooltip,
} from 'chart.js'
import { api } from './api'
import type { BmcInfo, BoardProfile, SensorReading } from './types'

Chart.register(LineController, LineElement, PointElement, LinearScale, CategoryScale, Tooltip, Legend, Filler)

const POLL_MS = 3000
const HISTORY_POINTS = 40
const CHART_SERIES = ['CPU_Tctl', 'MB_Air_Inlet', 'SYS_Air_Outlet']

const info = ref<BmcInfo | null>(null)
const profile = ref<BoardProfile | null>(null)
const sensors = ref<SensorReading[]>([])
const error = ref<string | null>(null)
const lastUpdate = ref<Date | null>(null)
const busyChannel = ref<number | null>(null)
const notice = ref<string | null>(null)
const drafts = ref<Record<number, number>>({})

const temperatures = computed(() => sensors.value.filter((s) => s.kind === 'Temperature'))
const tachometers = computed(() => sensors.value.filter((s) => s.kind === 'Rpm'))
const voltages = computed(() => sensors.value.filter((s) => s.kind === 'Voltage'))
const controllableChannels = computed(() => profile.value?.channels.filter((c) => c.controllable) ?? [])

/** Sensor names arrive as "CPU_FAN(96.0.32)"; the parenthetical is noise in the UI. */
function displayName(name: string): string {
  return name.replace(/\s*\([^)]*\)\s*$/, '')
}

function rpmFor(sensorName: string | null): number | null {
  if (!sensorName) return null
  const reading = sensors.value.find((s) => displayName(s.name) === sensorName)
  return reading ? Math.round(reading.value) : null
}

function draftFor(channel: number): number {
  return drafts.value[channel] ?? 50
}

function setDraft(channel: number, value: number): void {
  drafts.value = { ...drafts.value, [channel]: value }
}

async function applyDuty(channel: number): Promise<void> {
  busyChannel.value = channel
  notice.value = null
  try {
    const result = await api.setDuty(channel, draftFor(channel))
    notice.value = result.isSuccess
      ? `Канал ${channel}: задано ${result.dutyPercent}% (CC=0x${result.completionCode.toString(16).toUpperCase()})`
      : `Канал ${channel}: BMC отклонил запрос — код 0x${result.completionCode.toString(16).toUpperCase()}`
  } catch (e) {
    notice.value = `Ошибка записи: ${(e as Error).message}`
  } finally {
    busyChannel.value = null
  }
}

const historyLabels = ref<string[]>([])
const historyValues = ref<Record<string, number[]>>({})

const canvas = ref<HTMLCanvasElement | null>(null)
let chart: Chart | null = null

function pushHistory(sample: SensorReading[]): void {
  const label = new Date().toLocaleTimeString('ru-RU')
  historyLabels.value = [...historyLabels.value, label].slice(-HISTORY_POINTS)

  const next: Record<string, number[]> = { ...historyValues.value }
  for (const series of CHART_SERIES) {
    const reading = sample.find((s) => displayName(s.name) === series)
    const previous = next[series] ?? []
    next[series] = [...previous, reading ? Math.round(reading.value * 10) / 10 : Number.NaN].slice(-HISTORY_POINTS)
  }
  historyValues.value = next
}

function buildChart(): void {
  if (!canvas.value) return

  const palette: Record<string, string> = {
    CPU_Tctl: '#ff6b6b',
    MB_Air_Inlet: '#4dabf7',
    SYS_Air_Outlet: '#ffd43b',
  }

  chart = new Chart(canvas.value, {
    type: 'line',
    data: {
      labels: historyLabels.value,
      datasets: CHART_SERIES.map((series) => ({
        label: series,
        data: historyValues.value[series] ?? [],
        borderColor: palette[series],
        backgroundColor: palette[series],
        borderWidth: 2,
        pointRadius: 0,
        tension: 0.3,
        spanGaps: true,
      })),
    },
    options: {
      responsive: true,
      maintainAspectRatio: false,
      animation: false,
      interaction: { mode: 'index', intersect: false },
      scales: {
        y: {
          title: { display: true, text: '°C' },
          grid: { color: 'rgba(255,255,255,0.06)' },
          ticks: { color: '#9aa4b2' },
        },
        x: {
          grid: { display: false },
          ticks: { color: '#9aa4b2', maxTicksLimit: 8 },
        },
      },
      plugins: { legend: { labels: { color: '#e6e9ef', boxWidth: 12 } } },
    },
  })
}

watch([historyLabels, historyValues], () => {
  if (!chart) return
  chart.data.labels = historyLabels.value
  chart.data.datasets.forEach((dataset, index) => {
    const series = CHART_SERIES[index]
    dataset.data = historyValues.value[series] ?? []
  })
  chart.update('none')
})

async function refresh(): Promise<void> {
  try {
    const sample = await api.sensors()
    sensors.value = sample
    pushHistory(sample)
    lastUpdate.value = new Date()
    error.value = null
  } catch (e) {
    error.value = (e as Error).message
  }
}

let timer: number | undefined

onMounted(async () => {
  buildChart()
  try {
    info.value = await api.info()
    profile.value = await api.profile()
  } catch (e) {
    error.value = (e as Error).message
  }
  await refresh()
  timer = window.setInterval(refresh, POLL_MS)
})

onBeforeUnmount(() => {
  if (timer) window.clearInterval(timer)
  chart?.destroy()
})
</script>

<template>
  <div class="page">
    <header class="topbar">
      <div>
        <h1>Управление вентиляторами</h1>
        <p class="subtitle">
          {{ info?.boardName ?? 'плата не определена' }}
          <template v-if="info?.firmware"> · BMC {{ info.firmware }}</template>
          <template v-if="info?.ipmiVersion"> · IPMI {{ info.ipmiVersion }}</template>
        </p>
      </div>
      <div class="status">
        <span class="dot" :class="error ? 'dot-bad' : 'dot-ok'"></span>
        <span v-if="error">{{ error }}</span>
        <span v-else-if="lastUpdate">обновлено {{ lastUpdate.toLocaleTimeString('ru-RU') }}</span>
        <span v-else>ожидание данных…</span>
      </div>
    </header>

    <p v-if="info && !info.ipmiAvailable" class="alert alert-warn">
      IPMI недоступен: {{ info.error }} — управление вентиляторами работать не будет.
    </p>

    <section class="panel">
      <h2>Температуры</h2>
      <div class="cards">
        <article v-for="sensor in temperatures" :key="sensor.id" class="card">
          <span class="card-label">{{ displayName(sensor.name) }}</span>
          <span class="card-value">{{ sensor.value.toFixed(1) }}<small>{{ sensor.unit }}</small></span>
          <span v-if="sensor.criticalHigh" class="card-hint">критично {{ sensor.criticalHigh.toFixed(0) }}{{ sensor.unit }}</span>
        </article>
      </div>
    </section>

    <section class="panel">
      <h2>Динамика температур</h2>
      <div class="chart-wrap">
        <canvas ref="canvas"></canvas>
      </div>
    </section>

    <section class="panel">
      <h2>Вентиляторы</h2>
      <table class="grid-table">
        <thead>
          <tr>
            <th>Разъём</th>
            <th>Канал</th>
            <th>Обороты</th>
            <th>Скважность</th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="channel in profile?.channels ?? []" :key="channel.channel">
            <td>
              {{ channel.header }}
              <span v-if="!channel.controllable" class="tag tag-muted">не управляется</span>
            </td>
            <td class="mono">{{ channel.channel }}</td>
            <td class="mono">
              <template v-if="rpmFor(channel.rpmSensorName) !== null">
                {{ rpmFor(channel.rpmSensorName) }} RPM
              </template>
              <template v-else><span class="muted">—</span></template>
            </td>
            <td>
              <template v-if="channel.controllable">
                <input
                  type="range"
                  min="0"
                  max="100"
                  step="1"
                  :value="draftFor(channel.channel)"
                  @input="setDraft(channel.channel, Number(($event.target as HTMLInputElement).value))"
                />
                <span class="mono">{{ draftFor(channel.channel) }}%</span>
              </template>
              <span v-else class="muted">PWM не поддерживается</span>
            </td>
            <td>
              <button
                v-if="channel.controllable"
                :disabled="busyChannel !== null"
                @click="applyDuty(channel.channel)"
              >
                {{ busyChannel === channel.channel ? '…' : 'Применить' }}
              </button>
            </td>
          </tr>
        </tbody>
      </table>
      <p v-if="notice" class="alert">{{ notice }}</p>
      <p class="hint">
        На этой прошивке BMC нет режима «авто»: после остановки службы уставку нужно вернуть вручную.
        Каналы без PWM-поддержки (3-контактные вентиляторы) в список управления не попадают.
      </p>
    </section>

    <section class="panel">
      <h2>Обороты вентиляторов</h2>
      <div class="cards">
        <article v-for="sensor in tachometers" :key="sensor.id" class="card">
          <span class="card-label">{{ displayName(sensor.name) }}</span>
          <span class="card-value">{{ Math.round(sensor.value) }}<small>{{ sensor.unit }}</small></span>
        </article>
      </div>
    </section>

    <section class="panel">
      <h2>Напряжения</h2>
      <div class="cards">
        <article v-for="sensor in voltages" :key="sensor.id" class="card card-tight">
          <span class="card-label">{{ displayName(sensor.name) }}</span>
          <span class="card-value">{{ sensor.value.toFixed(2) }}<small>{{ sensor.unit }}</small></span>
        </article>
      </div>
    </section>

    <footer class="footer">
      Каналов под управлением: {{ controllableChannels.length }} из {{ profile?.channels.length ?? 0 }}
    </footer>
  </div>
</template>
