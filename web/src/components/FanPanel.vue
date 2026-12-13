<script setup lang="ts">
import { computed, ref } from 'vue'
import type { FanStatus } from '../types'

const props = defineProps<{
  fans: FanStatus[]
  rpms: Record<string, number | null>
  /** Сохранённая ручная скважность по каналам — чтобы слайдер не начинал с 50 %. */
  manual: Record<number, number>
  /** Результат проверки канала: не даёт управлять тем, что не реагирует на ШИМ. */
  capabilities: Record<number, string>
  /** Канал, который проверяется прямо сейчас; блокирует повторный запуск. */
  probing: number | null
}>()

const emit = defineEmits<{
  apply: [channel: number, duty: number]
  toggle: [channel: number]
  configure: [channel: number]
  probe: [channel: number]
}>()

const drafts = ref<Record<number, number>>({})
const busy = ref<number | null>(null)

/**
 * Каналом, который заведомо не реагирует на ШИМ (3-контактный вентилятор или пустой
 * разъём), нельзя управлять: ни переключатель режима, ни слайдер не имеют смысла.
 * Шестерёнка остаётся всегда — после замены вентилятора канал нужно проверить заново,
 * и это единственный вход в диалог.
 */
function operable(channel: number): boolean {
  const capability = props.capabilities[channel]
  return capability !== 'NotControllable' && capability !== 'NoFan'
}

function reasonFor(channel: number): string {
  return props.capabilities[channel] === 'NoFan'
    ? 'На разъёме нет вентилятора'
    : 'Вентилятор не реагирует на ШИМ (вероятно, 3-контактный)'
}

function draftFor(channel: number): number {
  return drafts.value[channel] ?? props.manual[channel] ?? 50
}

function setDraft(channel: number, value: number): void {
  drafts.value = { ...drafts.value, [channel]: value }
}

async function apply(channel: number): Promise<void> {
  busy.value = channel
  try {
    emit('apply', channel, draftFor(channel))
  } finally {
    window.setTimeout(() => (busy.value = null), 350)
  }
}

const rows = computed(() =>
  props.fans.map((fan) => {
    const manageable = operable(fan.channel)
    return {
      ...fan,
      rpm: props.rpms[fan.header] ?? null,
      manageable,
      blockedReason: manageable ? null : reasonFor(fan.channel),
    }
  }),
)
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
          <!-- Для канала без управления режим не показывают: переключатель заблокирован,
               и «авто/ручной» была бы ложью — регулировать всё равно нечем. -->
          <span
            v-if="row.manageable"
            class="chip chip-sm"
            :class="row.auto ? 'chip-auto' : 'chip-manual'"
          >
            {{ row.auto ? 'авто' : 'ручной' }}
          </span>
          <span v-if="row.failsafe" class="chip chip-sm chip-alarm">failsafe</span>
          <button
            v-if="!row.manageable"
            class="chip chip-sm chip-warn chip-action"
            :disabled="probing !== null"
            title="Проверить канал заново (~20 с)"
            @click="emit('probe', row.channel)"
          >
            {{
              probing === row.channel
                ? 'проверяем…'
                : capabilities[row.channel] === 'NoFan'
                  ? 'нет вентилятора'
                  : 'не управляется'
            }}
          </button>
        </span>

        <span class="num mono">
          <template v-if="row.auto && row.dutyPercent !== null">{{ row.dutyPercent }}%</template>
          <template v-else><span class="muted">—</span></template>
        </span>

        <span class="num mono">
          <template v-if="row.rpm !== null">{{ row.rpm }}<small> rpm</small></template>
          <template v-else><span class="muted">—</span></template>
        </span>

        <span class="fan-control">
          <button
            class="switch"
            :class="{ 'switch-on': row.auto }"
            :disabled="!row.manageable"
            :title="
              row.manageable
                ? row.auto
                  ? 'Переключить в ручной режим'
                  : 'Включить авторегулирование'
                : row.blockedReason + ': управление недоступно'
            "
            @click="emit('toggle', row.channel)"
          >
            <span class="switch-knob"></span>
          </button>

          <button class="gear" title="Настройки и проверка канала" @click="emit('configure', row.channel)">
            ⚙
          </button>

          <template v-if="row.manageable">
            <template v-if="!row.auto">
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
          </template>

          <span v-else class="blocked">{{ row.blockedReason }}</span>
        </span>
      </div>
    </div>
  </article>
</template>
