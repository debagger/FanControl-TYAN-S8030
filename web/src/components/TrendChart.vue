<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  Chart,
  Filler,
  LineController,
  LineElement,
  LinearScale,
  PointElement,
  Tooltip,
} from 'chart.js'
import zoomPlugin from 'chartjs-plugin-zoom'
import { localeTag, t } from '../lib/i18n'

Chart.register(LineController, LineElement, PointElement, LinearScale, Tooltip, Filler, zoomPlugin)

export interface ChartPoint {
  /** X axis is epoch ms: the scale is linear (real time), not categorical. */
  x: number
  /** null is a missed slot: the line breaks here, it does not stretch through the hole. */
  y: number | null
}

export interface ChartSeries {
  label: string
  color: string
  points: ChartPoint[]
}

const props = withDefaults(defineProps<{ series: ChartSeries[]; unit?: string }>(), {
  unit: '°C',
})

/** Width of the follow window; one hour by default. */
const DEFAULT_WINDOW_MS = 60 * 60 * 1000

const canvas = ref<HTMLCanvasElement | null>(null)
/** Following the present moment: the window slides right along with new data. */
const follow = ref(true)
let windowWidthMs = DEFAULT_WINDOW_MS

let chart: Chart | null = null

function formatTime(ms: number): string {
  return new Date(ms).toLocaleTimeString(localeTag(), { hour: '2-digit', minute: '2-digit', hour12: false })
}

/**
 * The range of loaded data — the numeric zoom and pan limits.
 * 'original' does not fit: it pins the follow window, and moving beyond
 * an hour becomes impossible (the loaded day is unavailable to the user).
 */
function dataBounds(): { min: number; max: number } | null {
  let min = Infinity
  let max = -Infinity
  for (const s of props.series) {
    for (const p of s.points) {
      if (p.x < min) min = p.x
      if (p.x > max) max = p.x
    }
  }
  return min <= max ? { min, max } : null
}

function apply(): void {
  if (!chart) return

  chart.data.datasets = props.series.map((s) => ({
    label: s.label,
    data: s.points,
    borderColor: s.color,
    backgroundColor: s.color,
    borderWidth: 1.75,
    pointRadius: 0,
    pointHoverRadius: 4,
    tension: 0.25,
    // History gaps are drawn as line breaks: the line does not stretch through holes.
    spanGaps: false,
  }))

  const bounds = dataBounds()
  if (bounds) {
    chart.options.plugins!.zoom!.limits = { x: { min: bounds.min, max: bounds.max } }
  }

  if (follow.value) {
    // The sliding window goes through the plugin's programmatic API (zoomScale), not
    // by writing scale.options.min/max directly: after the first gesture the plugin
    // pins the bounds in its own state and on the next update would overwrite the manual ones.
    // zoomScale redraws the chart itself — a second call is not needed.
    chart.zoomScale('x', { min: Date.now() - windowWidthMs, max: Date.now() }, 'none')
    return
  }

  chart.update('none')
}

/** A user gesture (wheel or drag): stop following "now". */
function stopFollowing(): void {
  follow.value = false
}

/** The "To now" button: return follow with the last window width. */
function goNow(): void {
  if (!chart) return
  const x = chart.scales.x
  if (x) windowWidthMs = Math.max(60_000, x.max - x.min)
  follow.value = true
  chart.zoomScale('x', { min: Date.now() - windowWidthMs, max: Date.now() }, 'none')
}

// Gesture detection independent of the plugin internals: wheel and drag
// (with a threshold — a single click does not count as a gesture).
let pointerDownAt: { x: number; y: number } | null = null

function onPointerDown(event: PointerEvent): void {
  pointerDownAt = { x: event.clientX, y: event.clientY }
  window.addEventListener('pointermove', onPointerMove)
}

function onPointerMove(event: PointerEvent): void {
  if (!pointerDownAt) return
  const moved = Math.abs(event.clientX - pointerDownAt.x) + Math.abs(event.clientY - pointerDownAt.y)
  if (moved > 4) stopFollowing()
}

function onPointerUp(): void {
  pointerDownAt = null
  window.removeEventListener('pointermove', onPointerMove)
}

onMounted(() => {
  if (!canvas.value) return

  chart = new Chart(canvas.value, {
    type: 'line',
    data: { datasets: [] },
    options: {
      responsive: true,
      maintainAspectRatio: false,
      animation: false,
      interaction: { mode: 'index', intersect: false },
      layout: { padding: { top: 4, right: 6, left: 0, bottom: 0 } },
      scales: {
        x: {
          type: 'linear',
          grid: { display: false },
          border: { color: '#1e252e' },
          ticks: {
            color: '#5f6b7a',
            font: { size: 10 },
            maxTicksLimit: 8,
            maxRotation: 0,
            callback: (value) => formatTime(Number(value)),
          },
        },
        y: {
          grid: { color: 'rgba(255,255,255,0.045)' },
          border: { display: false },
          ticks: { color: '#5f6b7a', font: { size: 10 }, padding: 6, maxTicksLimit: 6 },
        },
      },
      plugins: {
        legend: { display: false },
        zoom: {
          // Limits are set from the data range on every series change.
          limits: { x: {} },
          pan: { enabled: true, mode: 'x' },
          zoom: {
            mode: 'x',
            wheel: { enabled: true, speed: 0.05 },
            pinch: { enabled: true },
            drag: { enabled: true, modifierKey: 'shift' },
          },
        },
        tooltip: {
          backgroundColor: '#0d1116',
          borderColor: '#242c36',
          borderWidth: 1,
          titleColor: '#e8ecf1',
          bodyColor: '#c3ccd6',
          padding: 10,
          cornerRadius: 8,
          boxWidth: 8,
          boxHeight: 8,
          callbacks: {
            title: (items) => (items.length ? formatTime(Number(items[0].parsed.x)) : ''),
            label: (item) => ` ${item.dataset.label}: ${item.formattedValue} ${props.unit}`,
          },
        },
      },
    },
  })

  const el = canvas.value
  el.addEventListener('wheel', stopFollowing, { passive: true })
  el.addEventListener('pointerdown', onPointerDown)
  window.addEventListener('pointerup', onPointerUp)

  apply()
})

// chartSeries is a computed property returning a new array: the observer
// fires on the reference change, a deep traversal of thousands of points is not needed.
watch(() => props.series, apply)

onBeforeUnmount(() => {
  chart?.destroy()
  if (canvas.value) {
    canvas.value.removeEventListener('wheel', stopFollowing)
    canvas.value.removeEventListener('pointerdown', onPointerDown)
  }
  window.removeEventListener('pointerup', onPointerUp)
  window.removeEventListener('pointermove', onPointerMove)
})
</script>

<template>
  <div class="chart-host">
    <canvas ref="canvas"></canvas>
    <button v-if="!follow" class="chart-now" type="button" @click="goNow">{{ t('chart.toNow') }}</button>
  </div>
</template>