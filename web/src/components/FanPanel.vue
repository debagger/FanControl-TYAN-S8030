<script setup lang="ts">
import { computed, ref } from 'vue'
import type { FanStatus } from '../types'

const props = defineProps<{
  fans: FanStatus[]
  rpms: Record<string, number | null>
}>()

const emit = defineEmits<{
  apply: [channel: number, duty: number]
}>()

const drafts = ref<Record<number, number>>({})
const busy = ref<number | null>(null)

function draftFor(channel: number): number {
  return drafts.value[channel] ?? 50
}

function setDraft(channel: number, value: number): void {
  drafts.value = { ...drafts.value, [channel]: value }
}

async function apply(channel: number): Promise<void> {
  busy.value = channel
  try {
    emit('apply', channel, draftFor(channel))
  } finally {
    // Кнопка остаётся занятой ровно на время запроса; родитель снимает блокировку
    // через событие, поэтому здесь только короткая задержка от двойного клика.
    window.setTimeout(() => (busy.value = null), 350)
  }
}

const rows = computed(() => props.fans.map((fan) => ({
  ...fan,
  rpm: props.rpms[fan.header] ?? null,
})))
</script>

<template>
  <article class="panel panel-fans">
    <header class="panel-head">
      <h2>Вентиляторы</h2>
      <span class="panel-note">каналы PWM платы</span>
    </header>

    <div class="fan-table">
      <div class="fan-row fan-row-head">
        <span>Разъём</span>
        <span>Режим</span>
        <span class="num">Уставка</span>
        <span class="num">Обороты</span>
        <span>Управление</span>
      </div>

      <div v-for="row in rows" :key="row.channel" class="fan-row">
        <span class="fan-name">
          {{ row.header }}
          <em class="fan-channel">CH{{ row.channel }}</em>
        </span>

        <span>
          <span class="chip chip-sm" :class="row.auto ? 'chip-auto' : 'chip-manual'">
            {{ row.auto ? 'авто' : 'ручной' }}
          </span>
          <span v-if="row.failsafe" class="chip chip-sm chip-alarm">failsafe</span>
        </span>

        <span class="num mono">
          <template v-if="row.auto && row.dutyPercent !== null">{{ row.dutyPercent }}%</template>
          <template v-else-if="!row.auto"><span class="muted">—</span></template>
          <template v-else><span class="muted">—</span></template>
        </span>

        <span class="num mono">
          <template v-if="row.rpm !== null">{{ row.rpm }}<small> rpm</small></template>
          <template v-else><span class="muted">—</span></template>
        </span>

        <span class="fan-control">
          <template v-if="row.auto">
            <span class="muted small">управляется автоматически</span>
          </template>
          <template v-else>
            <input
              class="slider"
              type="range"
              min="0"
              max="100"
              step="1"
              :value="draftFor(row.channel)"
              @input="setDraft(row.channel, Number(($event.target as HTMLInputElement).value))"
            />
            <span class="mono draft">{{ draftFor(row.channel) }}%</span>
            <button class="btn" :disabled="busy !== null" @click="apply(row.channel)">Применить</button>
          </template>
        </span>
      </div>
    </div>
  </article>
</template>
