<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { api } from './api'
import type { BmcInfo, FanConfigDto, FanStatus, HistorySensor, SensorReading, SettingsDto, StatusDto } from './types'
import { baseName, DEFAULT_PINS } from './lib/format'
import DashboardView from './components/DashboardView.vue'
import DetailsView from './components/DetailsView.vue'
import FanSettingsDialog from './components/FanSettingsDialog.vue'
import SelView from './components/SelView.vue'

const POLL_MS = 2000

/** Окно загрузки истории — 24 ч (глубина хранения на службе). */
const HISTORY_LOAD_WINDOW_MS = 24 * 60 * 60 * 1000
/** Плановая догрузка хвоста: только пока вкладка видима. */
const HISTORY_TAIL_MS = 30_000
/** Первичный запрос: метаданные id↔name, окно ~1 минута; точки отбрасываются. */
const HISTORY_SEED_WINDOW_MS = 60_000

/**
 * Зерно основной загрузки согласуется с периодом цикла регулирования:
 * max(10, periodSeconds). При periodSeconds = 10 с и меньше это сырое разрешение
 * (10 с); при более медленном цикле — агрегаты сервера, и сетка не остаётся дырявой.
 */
function historyLoadIntervalSeconds(): number {
  return Math.max(10, status.value?.periodSeconds ?? 10)
}

const info = ref<BmcInfo | null>(null)
const sensors = ref<SensorReading[]>([])
const status = ref<StatusDto | null>(null)
const settings = ref<SettingsDto | null>(null)
const error = ref<string | null>(null)
const notice = ref<string | null>(null)
const updatedAt = ref<Date | null>(null)
const view = ref<'dashboard' | 'details' | 'sel'>('dashboard')
const configuring = ref<number | null>(null)
/** Канал, который проверяется сейчас: повторный запуск проверки блокируется. */
const probingChannel = ref<number | null>(null)
const historySensors = ref<HistorySensor[]>([])
const historySeries = ref<Map<string, [number, number][]>>(new Map())
const historyInterval = ref(10)
/** Начало окна истории из ответа сервера, мс эпохи (для выравнивания сетки). */
const historyFromMs = ref(0)

const pins = computed<string[]>(() => {
  const stored = settings.value?.ui?.dashboardPins
  return Array.isArray(stored) ? (stored as string[]) : DEFAULT_PINS
})

const configs = computed<FanConfigDto[]>(() => settings.value?.fans ?? [])
const fans = computed<FanStatus[]>(() => status.value?.fans ?? [])

/** Сохранённая ручная скважность: слайдер должен начинать с неё, а не с 50 %. */
/** Результаты проверки каналов: показывают, чем на самом деле можно управлять. */
const capabilities = computed<Record<number, string>>(() => {
  const map: Record<number, string> = {}
  for (const fan of settings.value?.fans ?? []) map[fan.channel] = fan.capability ?? 'Unknown'
  return map
})

const manualPercents = computed<Record<number, number>>(() => {
  const map: Record<number, number> = {}
  for (const fan of settings.value?.fans ?? []) map[fan.channel] = fan.manualPercent
  return map
})

const configuringFan = computed<FanConfigDto | null>(() => {
  if (configuring.value === null) return null
  return settings.value?.fans.find((f) => f.channel === configuring.value) ?? null
})

const rpms = computed<Record<string, number | null>>(() => {
  const map: Record<string, number | null> = {}
  for (const fan of fans.value) {
    const sensor = sensors.value.find((s) => baseName(s.name) === fan.header)
    map[fan.header] = sensor ? Math.round(sensor.value) : null
  }
  return map
})

const health = computed(() => {
  if (error.value) return { text: 'нет связи со службой', cls: 'chip-alarm' }
  if (info.value && !info.value.ipmiAvailable) return { text: 'IPMI недоступен', cls: 'chip-alarm' }
  if (status.value?.error) return { text: status.value.error, cls: 'chip-warn' }
  return { text: 'работает', cls: 'chip-ok' }
})

const updatedText = computed(() =>
  updatedAt.value ? `обновлено ${updatedAt.value.toLocaleTimeString('ru-RU')}` : 'ожидание данных',
)

function flash(text: string): void {
  notice.value = text
  window.setTimeout(() => {
    if (notice.value === text) notice.value = null
  }, 2600)
}

let lastHistoryFetch = 0
let wasErrored = false
/** Первичный запрос (метаданные) уже выполнен: основной загрузке есть чем фильтровать. */
let seeded = false

/**
 * Имена пинов -> id температурных сенсоров в метаданных истории. undefined, пока
 * первичный запрос не вернул метаданные: фильтр по id возможен только после него
 * (курца-и-яйцо). На графике только температуры — обороты/напряжения не грузим.
 * Если температурных пинов нет, возвращаем id всех закреплённых (ограниченный
 * набор вместо всех 51 сенсора): график в этом случае пуст в любом случае.
 */
const historySensorIds = computed<string[] | undefined>(() => {
  if (!historySensors.value.length) return undefined

  const idOf = (name: string, temperatureOnly: boolean): string | undefined => {
    const sensor = historySensors.value.find((s) => baseName(s.name) === name)
    if (!sensor) return undefined
    return temperatureOnly && sensor.kind !== 'Temperature' ? undefined : sensor.id
  }

  const temperatureIds = pins.value.map((name) => idOf(name, true)).filter((id): id is string => id !== undefined)
  if (temperatureIds.length) return temperatureIds

  const allIds = pins.value.map((name) => idOf(name, false)).filter((id): id is string => id !== undefined)
  return allIds.length ? allIds : undefined
})

/**
 * Первичный запрос: окно ~1 минута, без фильтра sensors — нужны только метаданные
 * «идентификатор ↔ имя» из реестра стора; сами точки отбрасываются.
 */
async function fetchHistorySeed(): Promise<boolean> {
  const now = Date.now()
  try {
    const response = await api.history({
      from: new Date(now - HISTORY_SEED_WINDOW_MS).toISOString(),
      to: new Date(now).toISOString(),
    })
    historySensors.value = response.sensors
    seeded = true
    return true
  } catch {
    return false
  }
}

/** Основная загрузка и хвост: окно 24 ч, зерно max(10, periodSeconds), фильтр по id температурных закреплённых сенсоров. */
async function fetchHistory(): Promise<void> {
  lastHistoryFetch = Date.now()

  const now = Date.now()
  try {
    const response = await api.history({
      from: new Date(now - HISTORY_LOAD_WINDOW_MS).toISOString(),
      to: new Date(now).toISOString(),
      interval: historyLoadIntervalSeconds(),
      sensors: historySensorIds.value,
    })

    historySensors.value = response.sensors
    historySeries.value = new Map(response.series.map((s) => [s.id, s.points]))
    historyInterval.value = response.intervalSeconds
    historyFromMs.value = new Date(response.from).getTime()
  } catch {
    // следующий такт повторит
  }
}

/** Первичный запрос (метаданные) → основная загрузка; метаданные повторяем, пока не получим. */
let historyInFlight = false

async function refreshHistory(): Promise<void> {
  // Хвостовая ветка refresh() и onMounted могут запустить загрузку одновременно —
  // второй вызов во время первого пропускаем, иначе на старте дублируются запросы.
  if (historyInFlight) return
  historyInFlight = true
  try {
    if (!seeded) {
      const ok = await fetchHistorySeed()
      if (!ok) return
    }
    await fetchHistory()
  } finally {
    historyInFlight = false
  }
}

// Смена закреплённых сенсоров меняет набор фильтра sensors — перезагружаем окно.
watch(
  () => pins.value.join(','),
  () => {
    if (seeded) void fetchHistory()
  },
)

async function refresh(): Promise<void> {
  // Настройки грузятся один раз при старте; если служба в этот момент была
  // недоступна, экран настроек оставался пустым навсегда. Повторяем, пока не получим.
  if (!settings.value) {
    try {
      settings.value = await api.settings()
    } catch {
      // повторим на следующем такте
    }
  }

  try {
    const [nextSensors, nextStatus] = await Promise.all([api.sensors(), api.status()])
    sensors.value = nextSensors
    status.value = nextStatus
    error.value = null

    const now = new Date()
    updatedAt.value = now

    // Восстановление после сбоя: подтянуть историю, чтобы дыра после рестарта
    // службы не висела до переключения таба.
    if (wasErrored) {
      wasErrored = false
      void refreshHistory()
    }

    // Плановая догрузка хвоста: раз в 30 с, только пока вкладка видима.
    if (document.visibilityState === 'visible' && Date.now() - lastHistoryFetch >= HISTORY_TAIL_MS) {
      void refreshHistory()
    }

    // Раз в десять секунд подтягиваем настройки: проверка каналов при старте службы
    // меняет возможности, и метки в таблице должны обновиться без перезагрузки страницы.
    if (++settingsTick % 5 === 0) {
      try {
        settings.value = await api.settings()
      } catch {
        // следующий опрос повторит
      }
    }
  } catch (e) {
    wasErrored = true
    error.value = (e as Error).message
  }
}

async function togglePin(name: string): Promise<void> {
  if (!settings.value) return

  const current = pins.value
  const next = current.includes(name) ? current.filter((value) => value !== name) : [...current, name]

  try {
    settings.value = await api.saveSettings({
      ...settings.value,
      ui: { ...(settings.value.ui ?? {}), dashboardPins: next },
    })
    flash(next.includes(name) ? `«${name}» добавлен на дашборд` : `«${name}» убран с дашборда`)
  } catch (e) {
    flash(`Не сохранено: ${(e as Error).message}`)
  }
}

async function applyDuty(channel: number, duty: number): Promise<void> {
  const fan = settings.value?.fans.find((f) => f.channel === channel)

  // Скважность нужно запомнить: иначе после перезагрузки страницы слайдер вернётся
  // к старому значению, а вентилятор останется на записанной уставке.
  if (fan && fan.manualPercent !== duty) {
    const saved = await persist(withFan({ ...fan, manualPercent: duty }))
    if (!saved) return
  }
  try {
    const result = await api.setDuty(channel, duty)
    flash(
      result.isSuccess
        ? `Канал ${channel}: задано ${result.dutyPercent}%`
        : `Канал ${channel}: BMC отклонил запрос (0x${result.completionCode.toString(16).toUpperCase()})`,
    )
  } catch (e) {
    flash((e as Error).message)
  }
}

/** Документ настроек с заменённым одним каналом. */
function withFan(updated: FanConfigDto): SettingsDto {
  const current = settings.value
  if (!current) throw new Error('настройки ещё не загружены')

  return {
    ...current,
    fans: current.fans.map((fan) => (fan.channel === updated.channel ? updated : fan)),
  }
}

async function persist(next: SettingsDto): Promise<boolean> {
  try {
    settings.value = await api.saveSettings(next)
    return true
  } catch (e) {
    flash(`Не сохранено: ${(e as Error).message}`)
    return false
  }
}

function openConfig(channel: number): void {
  configuring.value = channel
}

/**
 * Переключение ручной/авто из таблицы вентиляторов.
 * <p>
 * Включение авто без настроенных источников бессмысленно, поэтому первый раз оно
 * открывает диалог. Переключение в ручной фиксирует текущую скорость: цикл перестаёт
 * трогать канал, и без явной записи вентилятор остался бы на неизвестной уставке.
 */
async function toggleMode(channel: number): Promise<void> {
  const fan = settings.value?.fans.find((f) => f.channel === channel)
  if (!fan) return

  // Канал, который не реагирует на ШИМ, в авто не переводим: регулировать нечего.
  if (fan.capability === 'NotControllable' || fan.capability === 'NoFan') {
    flash(`${fan.header}: канал не управляется — сначала проверьте его в настройках`)
    return
  }

  if (fan.isAuto) {
    const runtime = status.value?.fans.find((f) => f.channel === channel)
    const currentDuty = runtime?.dutyPercent ?? fan.manualPercent

    if (await persist(withFan({ ...fan, mode: 'Manual', manualPercent: currentDuty }))) {
      try {
        await api.setDuty(channel, currentDuty)
        flash(`${fan.header}: ручной режим, зафиксировано ${currentDuty} %`)
      } catch (e) {
        flash((e as Error).message)
      }
    }
    return
  }

  if (fan.sources.length === 0) {
    // Первое включение: сначала настройки, иначе регулировать не по чему.
    configuring.value = channel
    return
  }

  if (await persist(withFan({ ...fan, mode: 'Auto' }))) {
    flash(`${fan.header}: авторегулирование включено`)
  }
}

/**
 * Повторная проверка канала: кнопка-чип в таблице и кнопка в диалоге.
 * Занимает около двадцати секунд, поэтому на это время блокируем другие проверки.
 */
async function probeChannel(channel: number): Promise<void> {
  if (probingChannel.value !== null) return

  probingChannel.value = channel
  try {
    const result = await api.probe(channel)
    flash(result.message)
    await reloadSettings()
  } catch (e) {
    flash((e as Error).message)
  } finally {
    probingChannel.value = null
  }
}

/** Результат проверки канала сохраняется службой — подтягиваем его, чтобы обновить метки. */
async function reloadSettings(): Promise<void> {
  try {
    settings.value = await api.settings()
  } catch {
    // следующий опрос повторит
  }
}

async function saveFanConfig(fan: FanConfigDto): Promise<void> {
  const saved = await persist(withFan({ ...fan, mode: 'Auto' }))
  configuring.value = null
  if (saved) flash(`${fan.header}: авторегулирование включено`)
}

let timer: number | undefined
let settingsTick = 0

function onVisibilityChange(): void {
  if (document.visibilityState === 'visible') void refreshHistory()
}

onMounted(async () => {
  // Ключ старой клиентской истории: больше не используется, чистим за собой.
  try {
    localStorage.removeItem('fancontrol.history.v1')
  } catch {
    // приватный режим — не критично
  }

  try {
    const [nextInfo, nextSettings] = await Promise.all([api.info(), api.settings()])
    info.value = nextInfo
    settings.value = nextSettings
  } catch (e) {
    error.value = (e as Error).message
  }

  await refresh()
  await refreshHistory()

  document.addEventListener('visibilitychange', onVisibilityChange)
  timer = window.setInterval(refresh, POLL_MS)
})

onBeforeUnmount(() => {
  if (timer) window.clearInterval(timer)
  document.removeEventListener('visibilitychange', onVisibilityChange)
})
</script>

<template>
  <div class="app">
    <header class="topbar">
      <div class="brand">
        <span class="brand-mark" aria-hidden="true"></span>
        <div class="brand-text">
          <h1>Fan Control</h1>
          <p>
            {{ info?.boardName ?? 'плата не определена' }}
            <template v-if="info?.firmware"> · BMC {{ info.firmware }}</template>
            <template v-if="info?.ipmiVersion"> · IPMI {{ info.ipmiVersion }}</template>
          </p>
        </div>
      </div>

      <nav class="tabs" aria-label="Экраны">
        <button class="tab" :class="{ 'tab-active': view === 'dashboard' }" @click="view = 'dashboard'">
          Дашборд
        </button>
        <button class="tab" :class="{ 'tab-active': view === 'details' }" @click="view = 'details'">
          Подробно
        </button>
        <button class="tab" :class="{ 'tab-active': view === 'sel' }" @click="view = 'sel'">
          События
        </button>
      </nav>

      <div class="topbar-meta">
        <span class="chip" :class="health.cls">{{ health.text }}</span>
        <span class="updated">{{ updatedText }}</span>
      </div>
    </header>

    <DashboardView
      v-if="view === 'dashboard'"
      :pins="pins"
      :sensors="sensors"
      :fans="fans"
      :configs="configs"
      :rpms="rpms"
      :manual="manualPercents"
      :capabilities="capabilities"
      :probing="probingChannel"
      :history-sensors="historySensors"
      :history-series="historySeries"
      :history-interval="historyInterval"
      :history-from-ms="historyFromMs"
      @apply="applyDuty"
      @toggle="toggleMode"
      @configure="openConfig"
      @probe="probeChannel"
    />

    <DetailsView v-else-if="view === 'details'" :sensors="sensors" :pins="pins" @toggle="togglePin" />

    <SelView v-else />

    <FanSettingsDialog
      v-if="configuringFan"
      :fan="configuringFan"
      :sensors="sensors"
      @save="saveFanConfig"
      @probed="reloadSettings"
      @close="configuring = null"
    />

    <transition name="toast">
      <p v-if="notice" class="toast">{{ notice }}</p>
    </transition>
  </div>
</template>
