<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { FanConfigDto, FanStatus, SensorReading, SettingsDto } from '../types'
import { baseName, fmt } from '../lib/format'

const props = defineProps<{
  settings: SettingsDto
  sensors: SensorReading[]
  fans: FanStatus[]
}>()

const emit = defineEmits<{
  save: [settings: SettingsDto, manualDuty: { channel: number; duty: number } | null]
}>()

/**
 * Копия для правки: отмена не должна трогать сохранённые настройки.
 * structuredClone здесь не годится — настройки приходят реактивным прокси Vue,
 * который он клонировать не умеет. Данные чисто JSON-ные, поэтому хватает сериализации.
 */
function cloneSettings(value: SettingsDto): SettingsDto {
  return JSON.parse(JSON.stringify(value)) as SettingsDto
}

const draft = ref<SettingsDto>(cloneSettings(props.settings))
const selected = ref(props.settings.fans[0]?.channel ?? 0)

watch(
  () => props.settings,
  (next) => {
    draft.value = cloneSettings(next)
  },
)

const temperatureSensors = computed(() =>
  props.sensors.filter((s) => s.kind === 'Temperature').map((s) => baseName(s.name)),
)

const selectedFan = computed(() => draft.value.fans.find((f) => f.channel === selected.value))

/** Живые показатели канала: без них порог настраивается вслепую. */
const live = computed(() => {
  const fan = selectedFan.value
  const status = props.fans.find((f) => f.channel === selected.value)
  if (!fan) return null

  const temperatures = fan.sources
    .map((source) => props.sensors.find((s) => baseName(s.name) === source.sensorName)?.value)
    .filter((value): value is number => value !== undefined && Number.isFinite(value))

  return {
    temperature: temperatures.length ? fmt(Math.max(...temperatures), 1) + ' °C' : '—',
    duty: status?.dutyPercent !== null && status?.dutyPercent !== undefined ? `${status.dutyPercent} %` : '—',
    target: status?.targetPercent !== null && status?.targetPercent !== undefined ? `${status.targetPercent} %` : '—',
    rpm: props.sensors.find((s) => baseName(s.name) === fan.header)?.value,
  }
})

function isAuto(fan: FanConfigDto): boolean {
  return fan.mode === 'Auto' && fan.sources.length > 0
}

const dirty = computed(() => JSON.stringify(draft.value) !== JSON.stringify(props.settings))

function setMode(mode: 'Auto' | 'Manual'): void {
  const fan = selectedFan.value
  if (!fan) return

  fan.mode = mode
  if (mode === 'Auto' && fan.sources.length === 0) addSource()
}

function addSource(): void {
  const fan = selectedFan.value
  if (!fan) return

  fan.sources.push({
    sensorName: temperatureSensors.value[0] ?? '',
    thresholdC: 70,
    bandC: 0,
  })
}

function removeSource(index: number): void {
  selectedFan.value?.sources.splice(index, 1)
}

function reset(): void {
  draft.value = cloneSettings(props.settings)
}

/** Проверки одного канала: сервер всё равно проверит, но так понятнее и раньше. */
function validateFan(fan: FanConfigDto): string | null {
  if (fan.manualPercent < 0 || fan.manualPercent > 100) {
    return `${fan.header}: ручная скважность должна быть 0..100 %.`
  }

  if (!isAuto(fan)) return null

  if (fan.minPercent < 0 || fan.minPercent > 99) {
    return `${fan.header}: минимум должен быть 0..99 %.`
  }

  if (fan.rampUpPercentPerSecond <= 0 || fan.rampDownPercentPerSecond <= 0) {
    return `${fan.header}: скорости изменения должны быть положительными.`
  }

  if (fan.sources.length === 0) {
    return `${fan.header}: для авторегулирования нужен хотя бы один источник температуры.`
  }

  for (const source of fan.sources) {
    if (!source.sensorName) return `${fan.header}: выберите датчик температуры.`
    if (source.thresholdC <= 0 || source.thresholdC > 150) {
      return `${fan.header}: порог ${source.sensorName} должен быть 1..150 °C.`
    }
    if (source.bandC < 0) return `${fan.header}: полоса не может быть отрицательной.`

    // Критическая температура обязана быть выше рабочего порога, иначе защита
    // срабатывала бы раньше обычного регулирования.
    if (fan.criticalC <= source.thresholdC) {
      return `${fan.header}: критическая ${fan.criticalC} °C должна быть выше порога ${source.thresholdC} °C.`
    }
  }

  return null
}

/**
 * Ошибки по каналам. Сохранение блокируется любой из них, поэтому неверный канал
 * помечается в списке — иначе ошибка «прячется» на невыбранном канале и кнопка
 * «Сохранить» просто неактивна без объяснения.
 */
const fanErrors = computed<Record<number, string>>(() => {
  const result: Record<number, string> = {}
  for (const fan of draft.value.fans) {
    const error = validateFan(fan)
    if (error) result[fan.channel] = error
  }
  return result
})

const periodError = computed(() =>
  draft.value.periodSeconds < 1 || draft.value.periodSeconds > 60 ? 'Период опроса должен быть 1..60 с.' : null,
)

const validationError = computed(
  () => periodError.value ?? Object.values(fanErrors.value)[0] ?? null,
)

const selectedError = computed(() =>
  selected.value !== null ? (fanErrors.value[selected.value] ?? null) : null,
)

function save(): void {
  if (validationError.value) return

  const fan = selectedFan.value
  const manualDuty = fan && !isAuto(fan) ? { channel: fan.channel, duty: fan.manualPercent } : null
  emit('save', draft.value, manualDuty)
}

defineExpose({ isAuto })
</script>

<template>
  <div class="view view-settings">
    <aside class="column column-settings">
      <article class="panel panel-channels">
        <header class="panel-head">
          <h2>Вентиляторы</h2>
          <span class="panel-note">{{ draft.fans.length }} каналов</span>
        </header>
        <div class="channels">
          <button
            v-for="fan in draft.fans"
            :key="fan.channel"
            class="channel"
            :class="{ 'channel-active': fan.channel === selected }"
            @click="selected = fan.channel"
          >
            <span class="channel-name">{{ fan.header }}</span>
            <span v-if="fanErrors[fan.channel]" class="channel-error" :title="fanErrors[fan.channel]">!</span>
            <span class="chip chip-sm" :class="isAuto(fan) ? 'chip-auto' : 'chip-manual'">
              {{ isAuto(fan) ? 'авто' : 'ручной' }}
            </span>
          </button>
        </div>
      </article>

      <article class="panel panel-general">
        <header class="panel-head">
          <h2>Общее</h2>
        </header>
        <div class="general-body">
          <label class="field">
            <span class="field-label">Период опроса, с</span>
            <input v-model.number="draft.periodSeconds" class="input" type="number" min="1" max="60" />
          </label>
          <p class="form-hint">
            Регулирование стартует сразу после сохранения: служба забирает управление
            каналами с источниками температуры.
          </p>
        </div>
      </article>
    </aside>

    <article v-if="selectedFan" class="panel panel-form">
      <header class="panel-head">
        <h2>{{ selectedFan.header }} · CH{{ selectedFan.channel }}</h2>
        <div class="form-actions">
          <span v-if="dirty" class="dirty">не сохранено</span>
          <button class="btn" :disabled="!dirty" @click="reset">Отмена</button>
          <button class="btn btn-primary" :disabled="!dirty || !!validationError" @click="save">
            Сохранить
          </button>
        </div>
      </header>

      <div v-if="live" class="live">
        <div class="stat">
          <span class="stat-label">Температура</span>
          <span class="stat-value mono">{{ live.temperature }}</span>
        </div>
        <div class="stat">
          <span class="stat-label">Скважность</span>
          <span class="stat-value mono">{{ live.duty }}</span>
        </div>
        <div class="stat">
          <span class="stat-label">Цель</span>
          <span class="stat-value mono">{{ live.target }}</span>
        </div>
        <div class="stat">
          <span class="stat-label">Обороты</span>
          <span class="stat-value mono">{{ live.rpm !== undefined ? Math.round(live.rpm) : '—' }}<small>rpm</small></span>
        </div>
      </div>

      <div class="form-body">
        <div class="field">
          <span class="field-label">Режим</span>
          <div class="segmented">
            <button
              class="segment"
              :class="{ 'segment-active': selectedFan.mode === 'Auto' }"
              @click="setMode('Auto')"
            >
              Авто
            </button>
            <button
              class="segment"
              :class="{ 'segment-active': selectedFan.mode === 'Manual' }"
              @click="setMode('Manual')"
            >
              Ручной
            </button>
          </div>
        </div>

        <template v-if="selectedFan.mode === 'Auto'">
          <div class="sources">
            <div class="source-row source-head">
              <span>Датчик температуры</span>
              <span>Порог, °C</span>
              <span>Полоса, °C</span>
              <span></span>
            </div>

            <div v-for="(source, index) in selectedFan.sources" :key="index" class="source-row">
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
              <input v-model.number="selectedFan.minPercent" class="input" type="number" min="0" max="99" />
            </label>
            <label class="field">
              <span class="field-label">Подъём, %/с</span>
              <input
                v-model.number="selectedFan.rampUpPercentPerSecond"
                class="input"
                type="number"
                step="0.1"
                min="0.1"
              />
            </label>
            <label class="field">
              <span class="field-label">Спад, %/с</span>
              <input
                v-model.number="selectedFan.rampDownPercentPerSecond"
                class="input"
                type="number"
                step="0.1"
                min="0.1"
              />
            </label>
            <label class="field">
              <span class="field-label">Критическая, °C</span>
              <input v-model.number="selectedFan.criticalC" class="input" type="number" min="1" max="150" />
            </label>
          </div>

          <p class="form-hint">
            Скважность растёт к 100 %, когда температура выше порога, и опускается к минимуму,
            когда все источники ниже своих порогов. Полоса 0 — ступенька; больше нуля — плавный
            рост внутри полосы.
          </p>
        </template>

        <template v-else>
          <label class="field">
            <span class="field-label">Скважность, %</span>
            <input v-model.number="selectedFan.manualPercent" class="slider" type="range" min="0" max="100" />
            <span class="mono manual-value">{{ selectedFan.manualPercent }}%</span>
          </label>
          <p class="form-hint">
            Ручной режим: служба не трогает канал, значение записывается сразу после сохранения.
          </p>
        </template>

        <p v-if="selectedError" class="form-error">{{ selectedError }}</p>
        <p v-else-if="validationError" class="form-error">
          Есть ошибка в другом канале: {{ validationError }}
        </p>
      </div>
    </article>
  </div>
</template>
