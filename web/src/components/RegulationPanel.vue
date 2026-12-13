<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { FanConfigDto, FanStatus, SensorReading } from '../types'
import { baseName } from '../lib/format'
import { t } from '../lib/i18n'

const props = defineProps<{
  fans: FanStatus[]
  configs: FanConfigDto[]
  sensors: SensorReading[]
  rpms: Record<string, number | null>
}>()

const emit = defineEmits<{ configure: [channel: number] }>()

/** Lower bound of the temperature scale, °C. Below it nobody operates anyway. */
const DOMAIN_MIN = 20

/**
 * The previous duty is kept outside reactivity: if it were read inside a computed
 * while written from a watch on that same computed, Vue would get a recursive update.
 */
const previousDuty = new Map<number, number>()
const trends = ref<Record<number, Loop['trend']>>({})

/**
 * One regulated parameter: sensor name, current value and its own threshold.
 * Each sensor has its own scale — otherwise one field cannot show where each
 * source's threshold is and how close the sensor currently is to it.
 */
interface LoopSource {
  name: string
  value: number | null
  threshold: number
  band: number
  over: boolean
}

interface LoopBase {
  channel: number
  header: string
  duty: number | null
  target: number | null
  failsafe: boolean
  rpm: number | null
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

      // Each source is computed separately: the user must see which sensors
      // the regulation follows and which of them is currently above its threshold.
      const sources: LoopSource[] = (config?.sources ?? []).map((source) => {
        const reading = byName.get(source.sensorName)
        const value = reading && Number.isFinite(reading.value) ? reading.value : null
        return {
          name: source.sensorName,
          value,
          threshold: source.thresholdC,
          band: source.bandC,
          over: value !== null && value > source.thresholdC,
        }
      })

      return {
        channel: fan.channel,
        header: fan.header,
        duty: fan.dutyPercent ?? null,
        target: fan.targetPercent ?? null,
        failsafe: fan.failsafe,
        rpm: props.rpms[fan.header] ?? null,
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

/**
 * The domain of all scales of one loop is shared: sensors stay comparable
 * to each other; what differs is their threshold, hysteresis zone and current marker position.
 */
function position(value: number, critical: number): number {
  const span = Math.max(1, critical - DOMAIN_MIN)
  const clamped = Math.min(critical, Math.max(DOMAIN_MIN, value))
  return ((clamped - DOMAIN_MIN) / span) * 100
}

function trendLabel(trend: Loop['trend']): string {
  return trend === 'up' ? t('reg.trend.up') : trend === 'down' ? t('reg.trend.down') : t('reg.trend.steady')
}

/** Labels read better without the BMC service suffixes. */
function pretty(name: string): string {
  return name.replace(/_Value$/, '').replace(/_/g, ' ')
}
</script>

<template>
  <article class="panel panel-regulation">
    <header class="panel-head">
      <h2>{{ t('reg.title') }}</h2>
      <span class="panel-note">{{ loops.length ? t('reg.loopsCount', { count: loops.length }) : t('reg.none') }}</span>
    </header>

    <div class="loop-list">
      <p v-if="!loops.length" class="empty">
        {{ t('reg.empty') }}
      </p>

      <article v-for="loop in loops" :key="loop.channel" class="loop-card">
        <header class="loop-head">
          <span class="loop-name">
            {{ loop.header }}
            <em class="fan-channel">CH{{ loop.channel }}</em>
          </span>
          <span v-if="loop.failsafe" class="chip chip-sm chip-alarm">failsafe</span>
          <span class="loop-rpm mono">{{ loop.rpm ?? '—' }}<small>rpm</small></span>
          <span class="loop-sep">/</span>
          <span class="loop-duty mono">{{ loop.duty ?? '—' }}<small>%</small></span>
          <button class="gear" :title="t('reg.gear.title')" @click="emit('configure', loop.channel)">⚙</button>
        </header>

        <div class="loop-sources">
          <span class="loop-sources-head">{{ t('reg.regulatedBy') }}</span>

          <!-- Each sensor has its own scale: threshold, hysteresis zone and value marker. -->
          <div
            v-for="source in loop.sources"
            :key="source.name"
            class="loop-source"
            :class="source.over ? 'src-over' : 'src-ok'"
          >
            <div class="loop-source-line">
              <span class="loop-source-name" :title="source.name">{{ pretty(source.name) }}</span>
              <span class="loop-source-value mono">{{ source.value !== null ? source.value.toFixed(1) + '°' : '—' }}</span>
              <span class="loop-source-threshold mono">/ {{ source.threshold }}°</span>
              <span class="loop-source-state" :class="source.over ? 'state-over' : 'state-ok'">
                {{ source.over ? t('reg.over') : t('reg.under') }}
              </span>
            </div>

            <div class="gauge">
              <div class="gauge-track"></div>

              <div
                v-show="source.band > 0"
                class="gauge-band"
                :style="{
                  left: position(source.threshold, loop.critical) + '%',
                  width:
                    position(source.threshold + source.band, loop.critical) -
                    position(source.threshold, loop.critical) +
                    '%',
                }"
              ></div>

              <div
                class="gauge-tick"
                :style="{ left: position(source.threshold, loop.critical) + '%' }"
                :title="t('reg.thresholdTitle', { value: source.threshold })"
              ></div>

              <div
                v-if="source.value !== null"
                class="gauge-temp"
                :class="{ 'gauge-temp-hot': source.value >= loop.critical }"
                :style="{ left: position(source.value, loop.critical) + '%' }"
              ></div>
            </div>
          </div>

          <!-- The loop's scales share one domain, so the bounds are labeled once. -->
          <div v-if="loop.sources.length" class="gauge-axis">
            <span>{{ DOMAIN_MIN }}°</span>
            <span>{{ loop.critical }}°</span>
          </div>
        </div>

        <div class="duty">
          <div class="duty-track">
            <div class="duty-fill" :style="{ width: (loop.duty ?? 0) + '%' }"></div>
            <div
              v-if="loop.target !== null"
              class="duty-target"
              :style="{ left: loop.target + '%' }"
              :title="t('reg.targetTitle', { value: loop.target })"
            ></div>
          </div>
        </div>

        <footer class="loop-stats">
          <span><i>{{ t('reg.stat.target') }}</i> {{ loop.target ?? '—' }}%</span>
          <span><i>{{ t('reg.stat.min') }}</i> {{ loop.minPercent }}%</span>
          <span>{{ t('reg.stat.ramp', { up: loop.rampUp, down: loop.rampDown }) }}</span>
          <span class="loop-trend" :class="'trend-' + loop.trend">{{ trendLabel(loop.trend) }}</span>
        </footer>
      </article>
    </div>
  </article>
</template>