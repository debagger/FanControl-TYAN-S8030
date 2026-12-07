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

Chart.register(LineController, LineElement, PointElement, LinearScale, Tooltip, Filler, zoomPlugin)

export interface ChartPoint {
  /** Ось X — мс эпохи: шкала линейная (реальное время), а не категорийная. */
  x: number
  /** null — пропущенный слот: линия здесь обрывается, а не тянется сквозь дыру. */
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

/** Ширина слежащего окна; по умолчанию — час. */
const DEFAULT_WINDOW_MS = 60 * 60 * 1000

const canvas = ref<HTMLCanvasElement | null>(null)
/** Следим за текущим моментом: окно скользит вправо вместе с новыми данными. */
const follow = ref(true)
let windowWidthMs = DEFAULT_WINDOW_MS

let chart: Chart | null = null

function formatTime(ms: number): string {
  return new Date(ms).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit', hour12: false })
}

/**
 * Диапазон загруженных данных — числовые пределы зума и панорамирования.
 * 'original' не годится: он закрепляет окно слежения, и отодвинуться дальше
 * часа становится невозможно (загруженные сутки недоступны пользователю).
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
    // Разрыв истории рисуется разрывом линии: сквозь дыры линия не тянется.
    spanGaps: false,
  }))

  const bounds = dataBounds()
  if (bounds) {
    chart.options.plugins!.zoom!.limits = { x: { min: bounds.min, max: bounds.max } }
  }

  if (follow.value) {
    // Скользящее окно — через программный API плагина (zoomScale), а не прямой
    // записью scale.options.min/max: после первого жеста плагин закрепляет
    // границы в своём состоянии и на следующем обновлении перетёр бы ручные.
    // zoomScale сам обновляет график — второй вызов не нужен.
    chart.zoomScale('x', { min: Date.now() - windowWidthMs, max: Date.now() }, 'none')
    return
  }

  chart.update('none')
}

/** Жест пользователя (колесо или перетаскивание): перестать следить за «сейчас». */
function stopFollowing(): void {
  follow.value = false
}

/** Кнопка «К текущему моменту»: вернуть слежение с последней шириной окна. */
function goNow(): void {
  if (!chart) return
  const x = chart.scales.x
  if (x) windowWidthMs = Math.max(60_000, x.max - x.min)
  follow.value = true
  chart.zoomScale('x', { min: Date.now() - windowWidthMs, max: Date.now() }, 'none')
}

// Детект жеста независимо от внутреннейностей плагина: колесо и перетаскивание
// (с порогом — одиночный клик жестом не считается).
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
          // Пределы выставляются из диапазона данных при каждом изменении series.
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

// chartSeries — вычисляемое свойство, возвращающее новый массив: наблюдатель
// срабатывает по смене ссылки, глубокий обход тысяч точек не нужен.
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
    <button v-if="!follow" class="chart-now" type="button" @click="goNow">К текущему моменту</button>
  </div>
</template>