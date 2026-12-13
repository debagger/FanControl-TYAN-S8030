<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { api } from '../api'
import type { SelEntry, SelInfo } from '../types'
import { t } from '../lib/i18n'

/** How many rows to render at once; "Show more" adds the same amount. */
const RENDER_STEP = 300

/** Retry pause while the journal is being filled in service memory. */
const RETRY_MS = 5000

const info = ref<SelInfo | null>(null)
const entries = ref<SelEntry[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
const renderLimit = ref(RENDER_STEP)
let retryTimer: number | undefined

/**
 * Summary and table in one request: the data comes from service memory, KCS does
 * not participate in the request. While the journal is being filled, retry after RETRY_MS.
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

/** Update from memory: instant, KCS does not participate. */
function reload(): void {
  window.clearTimeout(retryTimer)
  void load()
}

/** Newest on top; a limited slice — the DOM size. */
const rows = computed(() => entries.value.slice(-renderLimit.value).reverse())

const hasClockNotSet = computed(() => entries.value.some((entry) => entry.clockNotSet))

const filling = computed(() => info.value !== null && info.value.cacheState !== 'ready')

const progressText = computed(() => {
  if (filling.value) {
    return t('sel.filling', { loaded: entries.value.length, total: info.value?.entryCount ?? '—' })
  }
  return t('sel.count', { count: entries.value.length })
})

const canShowMore = computed(() => renderLimit.value < entries.value.length)

onMounted(load)
onUnmounted(() => window.clearTimeout(retryTimer))
</script>

<template>
  <div class="view view-sel">
    <section class="panel">
      <header class="panel-head">
        <h2>{{ t('sel.title') }}</h2>
        <div v-if="info" class="sel-summary">
          <span>{{ t('sel.version') }} <b>{{ info.version }}</b></span>
          <span>{{ t('sel.entries') }} <b>{{ info.entryCount }}</b></span>
          <span>{{ t('sel.free') }} <b>{{ info.freeSpaceBytes }} {{ t('sel.bytes') }}</b></span>
          <span>{{ t('sel.lastEntry') }} <b>{{ info.lastAddTime }}</b></span>
          <span>{{ t('sel.cleared') }} <b>{{ info.lastDeleteTime }}</b></span>
          <span v-if="info.bmcTime" :title="t('sel.bmcClockTitle')">
            {{ t('sel.bmcClock') }} <b>{{ info.bmcTime }}</b>
          </span>
        </div>
      </header>
      <div v-if="error" class="sel-toolbar">
        <span class="sel-error">{{ error }}</span>
        <button class="btn" type="button" @click="reload">{{ t('sel.retry') }}</button>
      </div>
    </section>

    <section class="panel">
      <div class="sel-toolbar">
        <span>{{ progressText }}</span>
        <span v-if="hasClockNotSet" class="sel-note" :title="t('sel.clockNotSetTitle')">
          {{ t('sel.clockNotSetNote') }}
        </span>
        <span class="sel-spacer"></span>
        <button v-if="canShowMore && !loading" class="btn" type="button" @click="renderLimit += RENDER_STEP">
          {{ t('sel.showMore') }}
        </button>
        <button class="btn" type="button" :disabled="loading" @click="reload">{{ t('sel.refresh') }}</button>
      </div>

      <div v-if="!loading && entries.length === 0 && !error && !filling" class="sel-toolbar">
        <span class="sel-note">{{ t('sel.empty') }}</span>
      </div>

      <div v-else class="sel-rows">
        <div class="sel-row sel-head">
          <span>{{ t('sel.col.id') }}</span>
          <span>{{ t('sel.col.time') }}</span>
          <span>{{ t('sel.col.source') }}</span>
          <span>{{ t('sel.col.sensor') }}</span>
          <span>{{ t('sel.col.type') }}</span>
          <span>{{ t('sel.col.description') }}</span>
          <span class="sel-data">{{ t('sel.col.data') }}</span>
        </div>
        <div v-for="entry in rows" :key="entry.recordId" class="sel-row">
          <span class="mono">{{ entry.recordId }}</span>
          <span class="sel-time mono">
            {{ entry.time }}<b v-if="entry.clockNotSet" class="sel-star" :title="t('sel.starTitle')">*</b>
          </span>
          <span class="sel-source" :title="t('sel.sourceTitle')">{{ entry.source }}</span>
          <span class="sel-sensor">{{ entry.sensor }}</span>
          <span class="sel-type-cell">{{ entry.sensorType }}</span>
          <span class="sel-desc" :title="entry.description">{{ entry.description }}</span>
          <span class="sel-data mono">{{ entry.rawData }}</span>
        </div>
      </div>
    </section>
  </div>
</template>