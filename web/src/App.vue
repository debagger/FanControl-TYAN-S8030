<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { api } from './api'
import type { BmcInfo, FanConfigDto, FanStatus, SensorReading, SettingsDto, StatusDto } from './types'
import { baseName, DEFAULT_PINS } from './lib/format'
import DashboardView, { type HistoryPoint } from './components/DashboardView.vue'
import DetailsView from './components/DetailsView.vue'
import SettingsView from './components/SettingsView.vue'

const POLL_MS = 2000
const HISTORY_POINTS = 60

const info = ref<BmcInfo | null>(null)
const sensors = ref<SensorReading[]>([])
const status = ref<StatusDto | null>(null)
const settings = ref<SettingsDto | null>(null)
const error = ref<string | null>(null)
const notice = ref<string | null>(null)
const updatedAt = ref<Date | null>(null)
const view = ref<'dashboard' | 'details' | 'settings'>('dashboard')
const history = ref<HistoryPoint[]>([])

const pins = computed<string[]>(() => {
  const stored = settings.value?.ui?.dashboardPins
  return Array.isArray(stored) ? (stored as string[]) : DEFAULT_PINS
})

const configs = computed<FanConfigDto[]>(() => settings.value?.fans ?? [])
const fans = computed<FanStatus[]>(() => status.value?.fans ?? [])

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

    const temps: Record<string, number> = {}
    for (const sensor of nextSensors) {
      if (sensor.kind === 'Temperature') temps[baseName(sensor.name)] = sensor.value
    }

    history.value = [
      ...history.value,
      { label: now.toLocaleTimeString('ru-RU', { hour12: false }), temps },
    ].slice(-HISTORY_POINTS)
  } catch (e) {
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

async function saveSettings(next: SettingsDto, manualDuty: { channel: number; duty: number } | null): Promise<void> {
  try {
    settings.value = await api.saveSettings(next)

    // Ручной канал служба не трогает, поэтому значение нужно записать самим —
    // иначе пользователь сохранит 40 %, а вентилятор останется на прежней уставке.
    if (manualDuty) await api.setDuty(manualDuty.channel, manualDuty.duty)

    flash('Настройки сохранены')
  } catch (e) {
    flash(`Не сохранено: ${(e as Error).message}`)
  }
}

let timer: number | undefined

onMounted(async () => {
  try {
    const [nextInfo, nextSettings] = await Promise.all([api.info(), api.settings()])
    info.value = nextInfo
    settings.value = nextSettings
  } catch (e) {
    error.value = (e as Error).message
  }

  await refresh()
  timer = window.setInterval(refresh, POLL_MS)
})

onBeforeUnmount(() => {
  if (timer) window.clearInterval(timer)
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
        <button class="tab" :class="{ 'tab-active': view === 'settings' }" @click="view = 'settings'">
          Настройки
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
      :history="history"
      @apply="applyDuty"
    />

    <DetailsView v-else-if="view === 'details'" :sensors="sensors" :pins="pins" @toggle="togglePin" />

    <SettingsView
      v-else-if="settings"
      :settings="settings"
      :sensors="sensors"
      :fans="fans"
      @save="saveSettings"
    />

    <transition name="toast">
      <p v-if="notice" class="toast">{{ notice }}</p>
    </transition>
  </div>
</template>
