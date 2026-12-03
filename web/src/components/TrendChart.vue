<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  CategoryScale,
  Chart,
  Filler,
  LineController,
  LineElement,
  LinearScale,
  PointElement,
  Tooltip,
} from 'chart.js'

Chart.register(LineController, LineElement, PointElement, LinearScale, CategoryScale, Tooltip, Filler)

export interface ChartSeries {
  label: string
  color: string
  data: number[]
}

const props = withDefaults(defineProps<{ labels: string[]; series: ChartSeries[]; unit?: string }>(), {
  unit: '°C',
})

const canvas = ref<HTMLCanvasElement | null>(null)
let chart: Chart | null = null

function datasets(): ChartSeries[] {
  return props.series
}

function apply(): void {
  if (!chart) return

  chart.data.labels = props.labels
  chart.data.datasets = datasets().map((s) => ({
    label: s.label,
    data: s.data,
    borderColor: s.color,
    backgroundColor: s.color,
    borderWidth: 1.75,
    pointRadius: 0,
    pointHoverRadius: 4,
    tension: 0.25,
    spanGaps: true,
  }))
  chart.update('none')
}

onMounted(() => {
  if (!canvas.value) return

  chart = new Chart(canvas.value, {
    type: 'line',
    data: { labels: [], datasets: [] },
    options: {
      responsive: true,
      maintainAspectRatio: false,
      animation: false,
      interaction: { mode: 'index', intersect: false },
      layout: { padding: { top: 4, right: 6, left: 0, bottom: 0 } },
      scales: {
        x: {
          grid: { display: false },
          border: { color: '#1e252e' },
          ticks: { color: '#5f6b7a', font: { size: 10 }, maxTicksLimit: 8, maxRotation: 0 },
        },
        y: {
          grid: { color: 'rgba(255,255,255,0.045)' },
          border: { display: false },
          ticks: { color: '#5f6b7a', font: { size: 10 }, padding: 6, maxTicksLimit: 6 },
        },
      },
      plugins: {
        legend: { display: false },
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
            label: (item) => ` ${item.dataset.label}: ${item.formattedValue} ${props.unit}`,
          },
        },
      },
    },
  })

  apply()
})

watch(() => [props.labels, props.series], apply, { deep: true })
onBeforeUnmount(() => chart?.destroy())
</script>

<template>
  <div class="chart-host">
    <canvas ref="canvas"></canvas>
  </div>
</template>
