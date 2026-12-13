<script setup lang="ts">
import { computed, ref } from 'vue'
import type { FanConfigDto, ProbeResult, SensorReading } from '../types'
import { api } from '../api'
import { baseName } from '../lib/format'
import { t } from '../lib/i18n'

const props = defineProps<{
  fan: FanConfigDto
  sensors: SensorReading[]
}>()

const emit = defineEmits<{
  save: [fan: FanConfigDto]
  close: []
  probed: []
}>()

/** A copy for editing: cancel must not change the saved settings. */
const draft = ref<FanConfigDto>(JSON.parse(JSON.stringify(props.fan)) as FanConfigDto)

const temperatureSensors = computed(() =>
  props.sensors.filter((s) => s.kind === 'Temperature').map((s) => baseName(s.name)),
)

function addSource(): void {
  draft.value.sources.push({
    sensorName: temperatureSensors.value[0] ?? '',
    thresholdC: 70,
    bandC: 0,
  })
}

function removeSource(index: number): void {
  draft.value.sources.splice(index, 1)
}

const probing = ref(false)
const probeResult = ref<ProbeResult | null>(null)

/**
 * Probing a channel takes about twenty seconds: the board cannot report what
 * is connected to the header, so the only reliable sign is to change the duty
 * and watch the tachometer.
 */
async function runProbe(): Promise<void> {
  probing.value = true
  probeResult.value = null

  try {
    probeResult.value = await api.probe(props.fan.channel)
    emit('probed')
  } catch (e) {
    probeResult.value = { capability: 'Unknown', rpmHigh: null, rpmLow: null, message: (e as Error).message }
  } finally {
    probing.value = false
  }
}

const capability = computed(() => probeResult.value?.capability ?? props.fan.capability)
const operable = computed(() => capability.value !== 'NotControllable' && capability.value !== 'NoFan')

const error = computed(() => {
  const fan = draft.value

  if (fan.sources.length === 0) {
    return t('dialog.err.noSources')
  }

  if (fan.minPercent < 0 || fan.minPercent > 99) return t('dialog.err.min')

  if (fan.rampUpPercentPerSecond <= 0 || fan.rampDownPercentPerSecond <= 0) {
    return t('dialog.err.ramp')
  }

  for (const source of fan.sources) {
    if (!source.sensorName) return t('dialog.err.sensor')
    if (source.thresholdC <= 0 || source.thresholdC > 150) {
      return t('dialog.err.threshold', { sensor: source.sensorName })
    }
    if (source.bandC < 0) return t('dialog.err.band')

    // Critical must be above the working threshold, otherwise the protection would
    // fire before the normal regulation and the threshold would lose its meaning.
    if (fan.criticalC <= source.thresholdC) {
      return t('dialog.err.critical', { critical: fan.criticalC, threshold: source.thresholdC })
    }
  }

  return null
})

function save(): void {
  if (error.value || !operable.value) return

  const fan = draft.value
  fan.mode = 'Auto'
  emit('save', fan)
}
</script>

<template>
  <div class="modal-overlay" @click.self="emit('close')">
    <section class="modal" role="dialog" aria-modal="true" aria-labelledby="fan-dialog-title">
      <header class="modal-head">
        <h3 id="fan-dialog-title">
          {{ fan.header }} <em>CH{{ fan.channel }}</em>
        </h3>
        <button class="icon-btn" :title="t('dialog.close')" @click="emit('close')">✕</button>
      </header>

      <div class="modal-body">
        <div class="sources">
          <div class="source-row source-head">
            <span>{{ t('dialog.col.sensor') }}</span>
            <span>{{ t('dialog.col.threshold') }}</span>
            <span>{{ t('dialog.col.band') }}</span>
            <span></span>
          </div>

          <div v-for="(source, index) in draft.sources" :key="index" class="source-row">
            <select v-model="source.sensorName" class="input">
              <option v-for="name in temperatureSensors" :key="name" :value="name">{{ name }}</option>
            </select>
            <input v-model.number="source.thresholdC" class="input" type="number" min="1" max="150" />
            <input v-model.number="source.bandC" class="input" type="number" min="0" max="50" />
            <button class="icon-btn" :title="t('dialog.removeSource')" @click="removeSource(index)">✕</button>
          </div>

          <button class="btn btn-ghost" @click="addSource">{{ t('dialog.addSource') }}</button>
        </div>

        <div class="fields-grid">
          <label class="field">
            <span class="field-label">{{ t('dialog.min') }}</span>
            <input v-model.number="draft.minPercent" class="input" type="number" min="0" max="99" />
          </label>
          <label class="field">
            <span class="field-label">{{ t('dialog.rampUp') }}</span>
            <input v-model.number="draft.rampUpPercentPerSecond" class="input" type="number" step="0.1" min="0.1" />
          </label>
          <label class="field">
            <span class="field-label">{{ t('dialog.rampDown') }}</span>
            <input v-model.number="draft.rampDownPercentPerSecond" class="input" type="number" step="0.1" min="0.1" />
          </label>
          <label class="field">
            <span class="field-label">{{ t('dialog.critical') }}</span>
            <input v-model.number="draft.criticalC" class="input" type="number" min="1" max="150" />
          </label>
        </div>

        <p class="form-hint">
          {{ t('dialog.hint') }}
        </p>

        <div class="probe">
          <button class="btn" :disabled="probing || fan.isAuto" @click="runProbe">
            {{ probing ? t('dialog.probe.running') : t('dialog.probe.button') }}
          </button>
          <span v-if="probeResult" class="probe-result" :class="'probe-' + probeResult.capability">
            {{ probeResult.message }}
          </span>
          <span v-else-if="fan.isAuto" class="probe-hint">
            {{ t('dialog.probe.autoHint') }}
          </span>
        </div>

        <p v-if="!operable" class="form-hint">
          {{ t('dialog.blockedHint') }}
        </p>

        <p v-if="error" class="form-error">{{ error }}</p>
      </div>

      <footer class="modal-foot">
        <button class="btn" @click="emit('close')">{{ t('dialog.cancel') }}</button>
        <button class="btn btn-primary" :disabled="!!error || !operable" @click="save">{{ t('dialog.save') }}</button>
      </footer>
    </section>
  </div>
</template>