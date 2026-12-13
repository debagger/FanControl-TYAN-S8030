<script setup lang="ts">
import { computed, ref } from 'vue'
import type { FanStatus } from '../types'
import { t } from '../lib/i18n'

const props = defineProps<{
  fans: FanStatus[]
  rpms: Record<string, number | null>
  /** Saved manual duty per channel — so the slider does not start at 50 %. */
  manual: Record<number, number>
  /** Channel probe result: keeps control away from what does not respond to PWM. */
  capabilities: Record<number, string>
  /** The channel being probed right now; blocks a re-run. */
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
 * A channel that is known not to respond to PWM (a 3-pin fan or an empty
 * header) must not be controlled: neither the mode switch nor the slider make sense.
 * The gear always stays — after a fan replacement the channel must be re-probed,
 * and this is the only entry into the dialog.
 */
function operable(channel: number): boolean {
  const capability = props.capabilities[channel]
  return capability !== 'NotControllable' && capability !== 'NoFan'
}

function reasonFor(channel: number): string {
  return props.capabilities[channel] === 'NoFan' ? t('fans.blocked.noFan') : t('fans.blocked.notControllable')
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
      <h2>{{ t('fans.title') }}</h2>
      <span class="panel-note">{{ t('fans.note') }}</span>
    </header>

    <div class="fan-table">
      <div class="fan-row fan-row-head">
        <span>{{ t('fans.col.header') }}</span>
        <span>{{ t('fans.col.mode') }}</span>
        <span class="num">{{ t('fans.col.setpoint') }}</span>
        <span class="num">{{ t('fans.col.rpm') }}</span>
        <span>{{ t('fans.col.control') }}</span>
      </div>

      <div v-for="row in rows" :key="row.channel" class="fan-row">
        <span class="fan-name">
          {{ row.header }}
          <em class="fan-channel">CH{{ row.channel }}</em>
        </span>

        <span>
          <!-- For a channel without control the mode is not shown: the switch is
               disabled, and "auto/manual" would be a lie — there is nothing to regulate. -->
          <span
            v-if="row.manageable"
            class="chip chip-sm"
            :class="row.auto ? 'chip-auto' : 'chip-manual'"
          >
            {{ row.auto ? t('fans.mode.auto') : t('fans.mode.manual') }}
          </span>
          <span v-if="row.failsafe" class="chip chip-sm chip-alarm">failsafe</span>
          <button
            v-if="!row.manageable"
            class="chip chip-sm chip-warn chip-action"
            :disabled="probing !== null"
            :title="t('fans.probe.title')"
            @click="emit('probe', row.channel)"
          >
            {{
              probing === row.channel
                ? t('fans.probing')
                : capabilities[row.channel] === 'NoFan'
                  ? t('fans.capability.noFan')
                  : t('fans.capability.notControllable')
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
                  ? t('fans.switch.toManual')
                  : t('fans.switch.toAuto')
                : t('fans.switch.blocked', { reason: row.blockedReason ?? '' })
            "
            @click="emit('toggle', row.channel)"
          >
            <span class="switch-knob"></span>
          </button>

          <button class="gear" :title="t('fans.gear.title')" @click="emit('configure', row.channel)">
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
              <button class="btn" :disabled="busy !== null" @click="apply(row.channel)">{{ t('fans.apply') }}</button>
            </template>
          </template>

          <span v-else class="blocked">{{ row.blockedReason }}</span>
        </span>
      </div>
    </div>
  </article>
</template>