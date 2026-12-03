<script setup lang="ts">
import { computed, ref } from 'vue'
import type { FanConfigDto, SensorReading } from '../types'
import { baseName } from '../lib/format'

const props = defineProps<{
  fan: FanConfigDto
  sensors: SensorReading[]
}>()

const emit = defineEmits<{
  save: [fan: FanConfigDto]
  close: []
}>()

/** Копия для правки: отмена не должна менять сохранённые настройки. */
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

const error = computed(() => {
  const fan = draft.value

  if (fan.sources.length === 0) {
    return 'Нужен хотя бы один источник температуры, иначе регулировать не по чему.'
  }

  if (fan.minPercent < 0 || fan.minPercent > 99) return 'Минимум должен быть 0..99 %.'

  if (fan.rampUpPercentPerSecond <= 0 || fan.rampDownPercentPerSecond <= 0) {
    return 'Скорости изменения должны быть положительными.'
  }

  for (const source of fan.sources) {
    if (!source.sensorName) return 'Выберите датчик температуры.'
    if (source.thresholdC <= 0 || source.thresholdC > 150) return `Порог ${source.sensorName} должен быть 1..150 °C.`
    if (source.bandC < 0) return 'Полоса не может быть отрицательной.'

    // Критическая обязана быть выше рабочего порога, иначе защита срабатывала бы
    // раньше обычного регулирования и порог терял смысл.
    if (fan.criticalC <= source.thresholdC) {
      return `Критическая ${fan.criticalC} °C должна быть выше порога ${source.thresholdC} °C.`
    }
  }

  return null
})

function save(): void {
  if (error.value) return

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
        <button class="icon-btn" title="Закрыть" @click="emit('close')">✕</button>
      </header>

      <div class="modal-body">
        <div class="sources">
          <div class="source-row source-head">
            <span>Датчик температуры</span>
            <span>Порог, °C</span>
            <span>Полоса, °C</span>
            <span></span>
          </div>

          <div v-for="(source, index) in draft.sources" :key="index" class="source-row">
            <select v-model="source.sensorName" class="input">
              <option v-for="name in temperatureSensors" :key="name" :value="name">{{ name }}</option>
            </select>
            <input v-model.number="source.thresholdC" class="input" type="number" min="1" max="150" />
            <input v-model.number="source.bandC" class="input" type="number" min="0" max="50" />
            <button class="icon-btn" title="Удалить источник" @click="removeSource(index)">✕</button>
          </div>

          <button class="btn btn-ghost" @click="addSource">+ Добавить источник</button>
        </div>

        <div class="fields-grid">
          <label class="field">
            <span class="field-label">Минимум, %</span>
            <input v-model.number="draft.minPercent" class="input" type="number" min="0" max="99" />
          </label>
          <label class="field">
            <span class="field-label">Подъём, %/с</span>
            <input v-model.number="draft.rampUpPercentPerSecond" class="input" type="number" step="0.1" min="0.1" />
          </label>
          <label class="field">
            <span class="field-label">Спад, %/с</span>
            <input v-model.number="draft.rampDownPercentPerSecond" class="input" type="number" step="0.1" min="0.1" />
          </label>
          <label class="field">
            <span class="field-label">Критическая, °C</span>
            <input v-model.number="draft.criticalC" class="input" type="number" min="1" max="150" />
          </label>
        </div>

        <p class="form-hint">
          Скважность растёт к 100 %, когда температура выше порога, и опускается к минимуму,
          когда все источники ниже своих порогов. Полоса 0 — ступенька; больше нуля — плавный
          рост внутри полосы.
        </p>

        <p v-if="error" class="form-error">{{ error }}</p>
      </div>

      <footer class="modal-foot">
        <button class="btn" @click="emit('close')">Отмена</button>
        <button class="btn btn-primary" :disabled="!!error" @click="save">Сохранить</button>
      </footer>
    </section>
  </div>
</template>
