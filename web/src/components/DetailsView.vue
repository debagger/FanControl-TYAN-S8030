<script setup lang="ts">
import { computed } from 'vue'
import type { SensorReading } from '../types'
import { baseName, fmt } from '../lib/format'

const props = defineProps<{
  sensors: SensorReading[]
  pins: string[]
}>()

const emit = defineEmits<{ toggle: [name: string] }>()

interface Group {
  key: string
  title: string
  items: SensorReading[]
}

const groups = computed<Group[]>(() => {
  const of = (kind: SensorReading['kind']) => props.sensors.filter((s) => s.kind === kind)
  return [
    { key: 'temp', title: 'Температуры', items: of('Temperature') },
    { key: 'fan', title: 'Вентиляторы', items: of('Rpm') },
    { key: 'volt', title: 'Напряжения', items: of('Voltage') },
    { key: 'power', title: 'Мощность', items: of('Power') },
  ].filter((group) => group.items.length > 0)
})

function digits(sensor: SensorReading): number {
  return sensor.kind === 'Voltage' ? 2 : sensor.kind === 'Temperature' ? 1 : 0
}

function isPinned(sensor: SensorReading): boolean {
  return props.pins.includes(baseName(sensor.name))
}

const pinnedReadings = computed(() =>
  props.pins.map((name) => {
    const sensor = props.sensors.find((s) => baseName(s.name) === name)
    return { name, sensor }
  }),
)
</script>

<template>
  <div class="view view-details">
    <article class="panel details-temps">
      <header class="panel-head">
        <h2>Температуры</h2>
        <span class="panel-note">{{ groups.find((g) => g.key === 'temp')?.items.length ?? 0 }} датчиков</span>
      </header>
      <div class="sensor-grid">
        <div v-for="sensor in groups.find((g) => g.key === 'temp')?.items ?? []" :key="sensor.id" class="sensor-row">
          <span class="sensor-name" :title="baseName(sensor.name)">{{ baseName(sensor.name) }}</span>
          <span class="sensor-value mono">{{ fmt(sensor.value, digits(sensor)) }}<small>{{ sensor.unit }}</small></span>
          <button
            class="pin"
            :class="{ 'pin-active': isPinned(sensor) }"
            :title="isPinned(sensor) ? 'Убрать с дашборда' : 'Добавить на дашборд'"
            @click="emit('toggle', baseName(sensor.name))"
          >
            {{ isPinned(sensor) ? '★' : '☆' }}
          </button>
        </div>
      </div>
    </article>

    <article class="panel details-fans">
      <header class="panel-head">
        <h2>Вентиляторы</h2>
        <span class="panel-note">обороты</span>
      </header>
      <div class="sensor-grid">
        <div v-for="sensor in groups.find((g) => g.key === 'fan')?.items ?? []" :key="sensor.id" class="sensor-row">
          <span class="sensor-name">{{ baseName(sensor.name) }}</span>
          <span class="sensor-value mono">{{ fmt(sensor.value, 0) }}<small>{{ sensor.unit }}</small></span>
          <button
            class="pin"
            :class="{ 'pin-active': isPinned(sensor) }"
            :title="isPinned(sensor) ? 'Убрать с дашборда' : 'Добавить на дашборд'"
            @click="emit('toggle', baseName(sensor.name))"
          >
            {{ isPinned(sensor) ? '★' : '☆' }}
          </button>
        </div>
      </div>
    </article>

    <article class="panel details-pins">
      <header class="panel-head">
        <h2>На дашборде</h2>
        <span class="panel-note">{{ pins.length }} выбрано</span>
      </header>
      <div class="sensor-grid">
        <div v-for="item in pinnedReadings" :key="item.name" class="sensor-row">
          <span class="sensor-name">{{ item.name }}</span>
          <span class="sensor-value mono">
            <template v-if="item.sensor">{{ fmt(item.sensor.value, digits(item.sensor)) }}<small>{{ item.sensor.unit }}</small></template>
            <template v-else><span class="muted">—</span></template>
          </span>
          <button class="pin pin-active" title="Убрать с дашборда" @click="emit('toggle', item.name)">★</button>
        </div>
        <p v-if="!pinnedReadings.length" class="empty">Отметьте датчики звёздочкой слева.</p>
      </div>
    </article>

    <article class="panel details-volt">
      <header class="panel-head">
        <h2>Напряжения</h2>
        <span class="panel-note">{{ groups.find((g) => g.key === 'volt')?.items.length ?? 0 }}</span>
      </header>
      <div class="sensor-grid">
        <div v-for="sensor in groups.find((g) => g.key === 'volt')?.items ?? []" :key="sensor.id" class="sensor-row">
          <span class="sensor-name">{{ baseName(sensor.name) }}</span>
          <span class="sensor-value mono">{{ fmt(sensor.value, 2) }}<small>{{ sensor.unit }}</small></span>
          <button
            class="pin"
            :class="{ 'pin-active': isPinned(sensor) }"
            :title="isPinned(sensor) ? 'Убрать с дашборда' : 'Добавить на дашборд'"
            @click="emit('toggle', baseName(sensor.name))"
          >
            {{ isPinned(sensor) ? '★' : '☆' }}
          </button>
        </div>
      </div>
    </article>

    <article class="panel details-power">
      <header class="panel-head">
        <h2>Мощность</h2>
        <span class="panel-note">{{ groups.find((g) => g.key === 'power')?.items.length ?? 0 }}</span>
      </header>
      <div class="sensor-grid">
        <div v-for="sensor in groups.find((g) => g.key === 'power')?.items ?? []" :key="sensor.id" class="sensor-row">
          <span class="sensor-name">{{ baseName(sensor.name) }}</span>
          <span class="sensor-value mono">{{ fmt(sensor.value, 0) }}<small>{{ sensor.unit }}</small></span>
          <button
            class="pin"
            :class="{ 'pin-active': isPinned(sensor) }"
            :title="isPinned(sensor) ? 'Убрать с дашборда' : 'Добавить на дашборд'"
            @click="emit('toggle', baseName(sensor.name))"
          >
            {{ isPinned(sensor) ? '★' : '☆' }}
          </button>
        </div>
      </div>
    </article>
  </div>
</template>
