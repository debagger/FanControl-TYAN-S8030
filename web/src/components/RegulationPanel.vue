<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { FanConfigDto, FanStatus, SensorReading } from '../types'
import { baseName } from '../lib/format'

const props = defineProps<{
  fans: FanStatus[]
  configs: FanConfigDto[]
  sensors: SensorReading[]
  rpms: Record<string, number | null>
}>()

const emit = defineEmits<{ configure: [channel: number] }>()

/** Нижняя граница шкалы температур, °C. Ниже неё всё равно никто не работает. */
const DOMAIN_MIN = 20

/**
 * Предыдущая скважность хранится вне реактивности: если читать её внутри computed,
 * а писать из watch на тот же computed, Vue получает рекурсивное обновление.
 */
const previousDuty = new Map<number, number>()
const trends = ref<Record<number, Loop['trend']>>({})

interface Threshold {
  value: number
  band: number
}

/** Один регулируемый параметр: имя датчика, текущее значение и порог. */
interface LoopSource {
  name: string
  value: number | null
  threshold: number
  over: boolean
}

interface LoopBase {
  channel: number
  header: string
  duty: number | null
  target: number | null
  failsafe: boolean
  rpm: number | null
  hottest: number | null
  thresholds: Threshold[]
  sources: LoopSource[]
  critical: number
  minPercent: number
  rampUp: number
  rampDown: number
}

type Loop = LoopBase & { trend: 'up' | 'down' | 'steady' }

const loopsBase = computed<LoopBase[]>(() => {
  const byName = new Map<string, SensorReading>()
  for (const sensor of props.sensors) byName.set(baseName(sensor.name), sensor)

  return props.fans
    .filter((fan) => fan.auto)
    .map((fan) => {
      const config = props.configs.find((c) => c.channel === fan.channel)

      // Каждый источник считается отдельно: пользователь должен видеть, по каким
      // датчикам идёт регулирование и какой из них сейчас выше своего порога.
      const sources: LoopSource[] = (config?.sources ?? []).map((source) => {
        const reading = byName.get(source.sensorName)
        const value = reading && Number.isFinite(reading.value) ? reading.value : null
        return {
          name: source.sensorName,
          value,
          threshold: source.thresholdC,
          over: value !== null && value > source.thresholdC,
        }
      })

      const temperatures = sources
        .map((source) => source.value)
        .filter((value): value is number => value !== null)

      return {
        channel: fan.channel,
        header: fan.header,
        duty: fan.dutyPercent ?? null,
        target: fan.targetPercent ?? null,
        failsafe: fan.failsafe,
        rpm: props.rpms[fan.header] ?? null,
        hottest: temperatures.length ? Math.max(...temperatures) : null,
        thresholds: (config?.sources ?? []).map((s) => ({ value: s.thresholdC, band: s.bandC })),
        sources,
        critical: config?.criticalC ?? 95,
        minPercent: config?.minPercent ?? 25,
        rampUp: config?.rampUpPercentPerSecond ?? 0,
        rampDown: config?.rampDownPercentPerSecond ?? 0,
      }
    })
})

watch(
  loopsBase,
  (list) => {
    const next: Record<number, Loop['trend']> = {}
    for (const loop of list) {
      if (loop.duty === null) {
        next[loop.channel] = 'steady'
        continue
      }

      const previous = previousDuty.get(loop.channel)
      next[loop.channel] =
        previous === undefined ? 'steady' : loop.duty > previous ? 'up' : loop.duty < previous ? 'down' : 'steady'
      previousDuty.set(loop.channel, loop.duty)
    }
    trends.value = next
  },
  { immediate: true },
)

const loops = computed<Loop[]>(() =>
  loopsBase.value.map((loop) => ({ ...loop, trend: trends.value[loop.channel] ?? 'steady' })),
)

function position(value: number, critical: number): number {
  const span = Math.max(1, critical - DOMAIN_MIN)
  const clamped = Math.min(critical, Math.max(DOMAIN_MIN, value))
  return ((clamped - DOMAIN_MIN) / span) * 100
}

function trendLabel(trend: Loop['trend']): string {
  return trend === 'up' ? '↑ повышаются' : trend === 'down' ? '↓ снижаются' : '→ держатся'
}

/** Подписи датчиков читаемее без служебных суффиксов BMC. */
function pretty(name: string): string {
  return name.replace(/_Value$/, '').replace(/_/g, ' ')
}
</script>

<template>
  <article class="panel panel-regulation">
    <header class="panel-head">
      <h2>Регулирование</h2>
      <span class="panel-note">{{ loops.length ? `контуров: ${loops.length}` : 'не настроено' }}</span>
    </header>

    <div class="loop-list">
      <p v-if="!loops.length" class="empty">
        Ни один вентилятор не переведён в авторежим. Настройте источники температуры
        на экране «Подробно».
      </p>

      <article v-for="loop in loops" :key="loop.channel" class="loop-card">
        <header class="loop-head">
          <span class="loop-name">
            {{ loop.header }}
            <em class="fan-channel">CH{{ loop.channel }}</em>
          </span>
          <span class="loop-badges">
            <span class="chip chip-sm chip-auto">авто</span>
            <span v-if="loop.failsafe" class="chip chip-sm chip-alarm">failsafe</span>
          </span>
          <button class="gear" title="Настройки регулирования" @click="emit('configure', loop.channel)">⚙</button>
          <span class="loop-duty mono">{{ loop.duty ?? '—' }}<small>%</small></span>
          <span class="loop-trend" :class="'trend-' + loop.trend">{{ trendLabel(loop.trend) }}</span>
        </header>

        <div class="gauge">
          <div class="gauge-track"></div>

          <div
            v-for="(threshold, index) in loop.thresholds"
            :key="'band' + index"
            v-show="threshold.band > 0"
            class="gauge-band"
            :style="{
              left: position(threshold.value, loop.critical) + '%',
              width: position(threshold.value + threshold.band, loop.critical) - position(threshold.value, loop.critical) + '%',
            }"
          ></div>

          <div
            v-for="(threshold, index) in loop.thresholds"
            :key="'tick' + index"
            class="gauge-tick"
            :style="{ left: position(threshold.value, loop.critical) + '%' }"
          >
            <span class="gauge-tick-label">{{ threshold.value }}°</span>
          </div>

          <div
            v-if="loop.hottest !== null"
            class="gauge-temp"
            :class="{ 'gauge-temp-hot': loop.hottest >= loop.critical }"
            :style="{ left: position(loop.hottest, loop.critical) + '%' }"
          >
            <span class="gauge-temp-label mono">{{ loop.hottest.toFixed(1) }}°</span>
          </div>

          <span class="gauge-bound gauge-bound-min">{{ DOMAIN_MIN }}°</span>
          <span class="gauge-bound gauge-bound-max">{{ loop.critical }}°</span>
        </div>

        <div class="duty">
          <div class="duty-track">
            <div class="duty-fill" :style="{ width: (loop.duty ?? 0) + '%' }"></div>
            <div
              v-if="loop.target !== null"
              class="duty-target"
              :style="{ left: loop.target + '%' }"
              :title="`цель ${loop.target}%`"
            ></div>
          </div>
        </div>

        <div class="loop-sources">
          <span class="loop-sources-head">Регулируется по</span>

          <div v-for="source in loop.sources" :key="source.name" class="loop-source">
            <span class="loop-source-name" :title="source.name">{{ pretty(source.name) }}</span>
            <span class="loop-source-value mono">{{ source.value !== null ? source.value.toFixed(1) + '°' : '—' }}</span>
            <span class="loop-source-threshold mono">порог {{ source.threshold }}°</span>
            <span class="loop-source-state" :class="source.over ? 'state-over' : 'state-ok'">
              {{ source.over ? 'выше' : 'ниже' }}
            </span>
          </div>
        </div>

        <footer class="loop-stats">
          <div class="stat">
            <span class="stat-label">Цель</span>
            <span class="stat-value mono">{{ loop.target ?? '—' }}<small>%</small></span>
          </div>
          <div class="stat">
            <span class="stat-label">Обороты</span>
            <span class="stat-value mono">{{ loop.rpm ?? '—' }}<small>rpm</small></span>
          </div>
        </footer>

        <div class="loop-settings">
          <span><i>Минимум</i> {{ loop.minPercent }}%</span>
          <span><i>Подъём</i> {{ loop.rampUp }} %/с</span>
          <span><i>Спад</i> {{ loop.rampDown }} %/с</span>
          <span><i>Критическая</i> {{ loop.critical }} °C</span>
        </div>
      </article>
    </div>
  </article>
</template>
