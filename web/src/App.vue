<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { api } from './api'
import type { BmcInfo, FanConfigDto, FanStatus, HistorySensor, SensorReading, SettingsDto, StatusDto } from './types'
import { baseName, DEFAULT_PINS } from './lib/format'
import { locale, localeTag, setLocale, t, type Locale } from './lib/i18n'
import DashboardView from './components/DashboardView.vue'
import DetailsView from './components/DetailsView.vue'
import FanSettingsDialog from './components/FanSettingsDialog.vue'
import SelView from './components/SelView.vue'

const POLL_MS = 2000

/** History load window — 24 h (the storage depth on the service). */
const HISTORY_LOAD_WINDOW_MS = 24 * 60 * 60 * 1000
/** Scheduled tail reload: only while the tab is visible. */
const HISTORY_TAIL_MS = 30_000
/** Initial request: id↔name metadata, ~1 minute window; points are discarded. */
const HISTORY_SEED_WINDOW_MS = 60_000

/**
 * The main-load grain is negotiated with the regulation loop period:
 * max(10, periodSeconds). At periodSeconds = 10 s or less this is raw resolution
 * (10 s); at a slower loop it is the server aggregates, and the grid stays intact.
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
/** The channel being probed right now: a re-run of the probe is blocked. */
const probingChannel = ref<number | null>(null)
const historySensors = ref<HistorySensor[]>([])
const historySeries = ref<Map<string, [number, number][]>>(new Map())
const historyInterval = ref(10)
/** Start of the history window from the server response, epoch ms (for grid alignment). */
const historyFromMs = ref(0)

const pins = computed<string[]>(() => {
  const stored = settings.value?.ui?.dashboardPins
  return Array.isArray(stored) ? (stored as string[]) : DEFAULT_PINS
})

const configs = computed<FanConfigDto[]>(() => settings.value?.fans ?? [])
const fans = computed<FanStatus[]>(() => status.value?.fans ?? [])

/** Saved manual duty: the slider must start from it, not from 50 %. */
/** Channel probe results: they show what is actually controllable. */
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
  if (error.value) return { text: t('health.noService'), cls: 'chip-alarm' }
  if (info.value && !info.value.ipmiAvailable) return { text: t('health.ipmiDown'), cls: 'chip-alarm' }
  if (status.value?.error) return { text: status.value.error, cls: 'chip-warn' }
  return { text: t('health.running'), cls: 'chip-ok' }
})

const updatedText = computed(() =>
  updatedAt.value ? t('updated.at', { time: updatedAt.value.toLocaleTimeString(localeTag()) }) : t('updated.waiting'),
)

function flash(text: string): void {
  notice.value = text
  window.setTimeout(() => {
    if (notice.value === text) notice.value = null
  }, 2600)
}

function onLocaleChange(event: Event): void {
  setLocale((event.target as HTMLSelectElement).value as Locale)
}

let lastHistoryFetch = 0
let wasErrored = false
/** The initial request (metadata) has run: the main load has something to filter by. */
let seeded = false

/**
 * Pin names -> temperature sensor ids in the history metadata. undefined until
 * the initial request returns the metadata: filtering by id is only possible
 * after it (chicken-and-egg). The chart shows temperatures only — rpm/voltages
 * are not loaded. If there are no temperature pins, all pinned ids are returned
 * (a limited set instead of all 51 sensors): the chart is empty in that case anyway.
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
 * Initial request: ~1 minute window, without the sensors filter — only the
 * "id ↔ name" metadata from the store registry is needed; the points are discarded.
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

/** Main load and tail: 24 h window, grain max(10, periodSeconds), id filter of pinned temperature sensors. */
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
    // the next tick retries
  }
}

/** Initial request (metadata) → main load; metadata is repeated until it arrives. */
let historyInFlight = false

async function refreshHistory(): Promise<void> {
  // The tail branch of refresh() and onMounted can start a load simultaneously —
  // skip the second call while the first is running, otherwise requests duplicate at startup.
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

// Changing the pinned sensors changes the sensors filter set — reload the window.
watch(
  () => pins.value.join(','),
  () => {
    if (seeded) void fetchHistory()
  },
)

async function refresh(): Promise<void> {
  // Settings load once at startup; if the service was down at that moment,
  // the settings screen would stay empty forever. Repeat until it arrives.
  if (!settings.value) {
    try {
      settings.value = await api.settings()
    } catch {
      // retry on the next tick
    }
  }

  try {
    const [nextSensors, nextStatus] = await Promise.all([api.sensors(), api.status()])
    sensors.value = nextSensors
    status.value = nextStatus
    error.value = null

    const now = new Date()
    updatedAt.value = now

    // Recovery after a failure: pull history so the gap after a service restart
    // does not hang until the tab is switched.
    if (wasErrored) {
      wasErrored = false
      void refreshHistory()
    }

    // Scheduled tail reload: every 30 s, only while the tab is visible.
    if (document.visibilityState === 'visible' && Date.now() - lastHistoryFetch >= HISTORY_TAIL_MS) {
      void refreshHistory()
    }

    // Every ten seconds pull settings: the channel probe at service start changes
    // capabilities, and the labels in the table must update without a page reload.
    if (++settingsTick % 5 === 0) {
      try {
        settings.value = await api.settings()
      } catch {
        // the next poll retries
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
    flash(next.includes(name) ? t('notice.pinAdded', { name }) : t('notice.pinRemoved', { name }))
  } catch (e) {
    flash(t('notice.notSaved', { message: (e as Error).message }))
  }
}

async function applyDuty(channel: number, duty: number): Promise<void> {
  const fan = settings.value?.fans.find((f) => f.channel === channel)

  // The duty must be remembered: otherwise after a page reload the slider would
  // return to the old value while the fan stays at the written setpoint.
  if (fan && fan.manualPercent !== duty) {
    const saved = await persist(withFan({ ...fan, manualPercent: duty }))
    if (!saved) return
  }
  try {
    const result = await api.setDuty(channel, duty)
    flash(
      result.isSuccess
        ? t('notice.dutySet', { channel, duty: result.dutyPercent })
        : t('notice.dutyRejected', { channel, code: result.completionCode.toString(16).toUpperCase() }),
    )
  } catch (e) {
    flash((e as Error).message)
  }
}

/** The settings document with one channel replaced. */
function withFan(updated: FanConfigDto): SettingsDto {
  const current = settings.value
  if (!current) throw new Error(t('error.settingsNotLoaded'))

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
    flash(t('notice.notSaved', { message: (e as Error).message }))
    return false
  }
}

function openConfig(channel: number): void {
  configuring.value = channel
}

/**
 * Manual/auto toggle from the fans table.
 * <p>
 * Enabling auto without configured sources is pointless, so the first time it
 * opens the dialog. Switching to manual pins the current speed: the loop stops
 * touching the channel, and without an explicit write the fan would remain at
 * an unknown setpoint.
 */
async function toggleMode(channel: number): Promise<void> {
  const fan = settings.value?.fans.find((f) => f.channel === channel)
  if (!fan) return

  // A channel that does not respond to PWM is not switched to auto: there is nothing to regulate.
  if (fan.capability === 'NotControllable' || fan.capability === 'NoFan') {
    flash(t('notice.channelLocked', { header: fan.header }))
    return
  }

  if (fan.isAuto) {
    const runtime = status.value?.fans.find((f) => f.channel === channel)
    const currentDuty = runtime?.dutyPercent ?? fan.manualPercent

    if (await persist(withFan({ ...fan, mode: 'Manual', manualPercent: currentDuty }))) {
      try {
        await api.setDuty(channel, currentDuty)
        flash(t('notice.manualMode', { header: fan.header, duty: currentDuty }))
      } catch (e) {
        flash((e as Error).message)
      }
    }
    return
  }

  if (fan.sources.length === 0) {
    // First enable: settings first, otherwise there is nothing to regulate by.
    configuring.value = channel
    return
  }

  if (await persist(withFan({ ...fan, mode: 'Auto' }))) {
    flash(t('notice.autoEnabled', { header: fan.header }))
  }
}

/**
 * Re-probe of a channel: the chip button in the table and the button in the dialog.
 * It takes about twenty seconds, so other probes are blocked meanwhile.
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

/** The channel probe result is stored by the service — pull it to refresh the labels. */
async function reloadSettings(): Promise<void> {
  try {
    settings.value = await api.settings()
  } catch {
    // the next poll retries
  }
}

async function saveFanConfig(fan: FanConfigDto): Promise<void> {
  const saved = await persist(withFan({ ...fan, mode: 'Auto' }))
  configuring.value = null
  if (saved) flash(t('notice.autoEnabled', { header: fan.header }))
}

let timer: number | undefined
let settingsTick = 0

function onVisibilityChange(): void {
  if (document.visibilityState === 'visible') void refreshHistory()
}

onMounted(async () => {
  // Key of the old client-side history: no longer used, clean up after itself.
  try {
    localStorage.removeItem('fancontrol.history.v1')
  } catch {
    // private mode — not critical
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
            {{ info?.boardName ?? t('board.unknown') }}
            <template v-if="info?.firmware"> · BMC {{ info.firmware }}</template>
            <template v-if="info?.ipmiVersion"> · IPMI {{ info.ipmiVersion }}</template>
          </p>
        </div>
      </div>

      <nav class="tabs" :aria-label="t('nav.screens')">
        <button class="tab" :class="{ 'tab-active': view === 'dashboard' }" @click="view = 'dashboard'">
          {{ t('tab.dashboard') }}
        </button>
        <button class="tab" :class="{ 'tab-active': view === 'details' }" @click="view = 'details'">
          {{ t('tab.details') }}
        </button>
        <button class="tab" :class="{ 'tab-active': view === 'sel' }" @click="view = 'sel'">
          {{ t('tab.sel') }}
        </button>
      </nav>

      <div class="topbar-meta">
        <select class="lang-select" :value="locale" :title="t('lang.label')" @change="onLocaleChange">
          <option value="en">EN</option>
          <option value="ru">RU</option>
        </select>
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