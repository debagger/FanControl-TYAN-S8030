<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { api } from '../api'
import type { SelEntry, SelInfo } from '../types'

/** Сколько строк отрисовывать сразу; «Показать ещё» добавляет ещё столько же. */
const RENDER_STEP = 300

/** Пауза повтора, пока журнал наполняется в памяти службы. */
const RETRY_MS = 5000

const info = ref<SelInfo | null>(null)
const entries = ref<SelEntry[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
const renderLimit = ref(RENDER_STEP)
let retryTimer: number | undefined

/**
 * Сводка и таблица одним запросом: данные берутся из памяти службы, KCS в запросе
 * не участвует. Пока журнал наполняется, повтор через RETRY_MS.
 */
async function load(): Promise<void> {
  if (loading.value) return
  loading.value = true
  error.value = null
  try {
    const [infoResponse, entriesResponse] = await Promise.all([api.selInfo(), api.selEntries()])
    info.value = infoResponse
    entries.value = entriesResponse.entries
    if (entriesResponse.loading) scheduleRetry()
  } catch (e) {
    error.value = (e as Error).message
  } finally {
    loading.value = false
  }
}

function scheduleRetry(): void {
  window.clearTimeout(retryTimer)
  retryTimer = window.setTimeout(() => {
    void load()
  }, RETRY_MS)
}

/** Обновление из памяти: мгновенное, KCS не участвует. */
function reload(): void {
  window.clearTimeout(retryTimer)
  void load()
}

/** Новые сверху; ограниченный срез — размер DOM. */
const rows = computed(() => entries.value.slice(-renderLimit.value).reverse())

const hasClockNotSet = computed(() => entries.value.some((entry) => entry.clockNotSet))

const filling = computed(() => info.value !== null && info.value.cacheState !== 'ready')

const progressText = computed(() => {
  if (filling.value) {
    return `Наполнение журнала… ${entries.value.length} из ${info.value?.entryCount ?? '—'}`
  }
  return `${entries.value.length} записей`
})

const canShowMore = computed(() => renderLimit.value < entries.value.length)

onMounted(load)
onUnmounted(() => window.clearTimeout(retryTimer))
</script>

<template>
  <div class="view view-sel">
    <section class="panel">
      <header class="panel-head">
        <h2>ЖУРНАЛ СОБЫТИЙ BMC</h2>
        <div v-if="info" class="sel-summary">
          <span>версия SEL <b>{{ info.version }}</b></span>
          <span>записей <b>{{ info.entryCount }}</b></span>
          <span>свободно <b>{{ info.freeSpaceBytes }} байт</b></span>
          <span>последняя запись <b>{{ info.lastAddTime }}</b></span>
          <span>очистка <b>{{ info.lastDeleteTime }}</b></span>
          <span v-if="info.bmcTime" title="Часы BMC хранят локальное настенное время хоста как эпоху UTC">
            часы BMC <b>{{ info.bmcTime }}</b>
          </span>
        </div>
      </header>
      <div v-if="error" class="sel-toolbar">
        <span class="sel-error">{{ error }}</span>
        <button class="btn" type="button" @click="reload">Повторить</button>
      </div>
    </section>

    <section class="panel">
      <div class="sel-toolbar">
        <span>{{ progressText }}</span>
        <span v-if="hasClockNotSet" class="sel-note" title="Метка времени раньше установки часов BMC — время таких записей недостоверно">
          есть записи эпохи неустановленных часов BMC (отмечены *)
        </span>
        <span class="sel-spacer"></span>
        <button v-if="canShowMore && !loading" class="btn" type="button" @click="renderLimit += RENDER_STEP">
          Показать ещё
        </button>
        <button class="btn" type="button" :disabled="loading" @click="reload">Обновить</button>
      </div>

      <div v-if="!loading && entries.length === 0 && !error && !filling" class="sel-toolbar">
        <span class="sel-note">Журнал пуст</span>
      </div>

      <div v-else class="sel-rows">
        <div class="sel-row sel-head">
          <span>№</span>
          <span>время BMC</span>
          <span>источник</span>
          <span>сенсор</span>
          <span>тип события</span>
          <span>описание</span>
          <span class="sel-data">данные</span>
        </div>
        <div v-for="entry in rows" :key="entry.recordId" class="sel-row">
          <span class="mono">{{ entry.recordId }}</span>
          <span class="sel-time mono">
            {{ entry.time }}<b v-if="entry.clockNotSet" class="sel-star" title="Часы BMC не были установлены — время недостоверно">*</b>
          </span>
          <span class="sel-source" title="Идентификатор генератора записи">{{ entry.source }}</span>
          <span class="sel-sensor">{{ entry.sensor }}</span>
          <span class="sel-type-cell">{{ entry.sensorType }}</span>
          <span class="sel-desc" :title="entry.description">{{ entry.description }}</span>
          <span class="sel-data mono">{{ entry.rawData }}</span>
        </div>
      </div>
    </section>
  </div>
</template>