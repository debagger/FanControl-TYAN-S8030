import { ref, watch } from 'vue'

export type Locale = 'en' | 'ru'

const en = {
  // App frame
  'tab.dashboard': 'Dashboard',
  'tab.details': 'Details',
  'tab.sel': 'Events',
  'nav.screens': 'Screens',
  'board.unknown': 'board not identified',
  'health.noService': 'no connection to the service',
  'health.ipmiDown': 'IPMI unavailable',
  'health.running': 'running',
  'updated.at': 'updated {time}',
  'updated.waiting': 'waiting for data',
  'lang.label': 'Interface language',

  // Toast notices
  'notice.pinAdded': '"{name}" added to dashboard',
  'notice.pinRemoved': '"{name}" removed from dashboard',
  'notice.notSaved': 'Not saved: {message}',
  'notice.dutySet': 'Channel {channel}: duty set to {duty}%',
  'notice.dutyRejected': 'Channel {channel}: BMC rejected the request (0x{code})',
  'notice.channelLocked': '{header}: channel not controllable — probe it in settings first',
  'notice.manualMode': '{header}: manual mode, pinned at {duty} %',
  'notice.autoEnabled': '{header}: auto-regulation enabled',
  'error.settingsNotLoaded': 'settings not loaded yet',

  // Fans panel
  'fans.title': 'Fans',
  'fans.note': 'board PWM channels',
  'fans.col.header': 'Header',
  'fans.col.mode': 'Mode',
  'fans.col.setpoint': 'Setpoint',
  'fans.col.rpm': 'RPM',
  'fans.col.control': 'Control',
  'fans.mode.auto': 'auto',
  'fans.mode.manual': 'manual',
  'fans.blocked.noFan': 'No fan on the header',
  'fans.blocked.notControllable': 'Fan does not respond to PWM (likely 3-pin)',
  'fans.probe.title': 'Re-probe channel (~20 s)',
  'fans.probing': 'probing…',
  'fans.capability.noFan': 'no fan',
  'fans.capability.notControllable': 'not controllable',
  'fans.switch.toManual': 'Switch to manual mode',
  'fans.switch.toAuto': 'Enable auto-regulation',
  'fans.switch.blocked': '{reason}: control unavailable',
  'fans.gear.title': 'Channel settings and probe',
  'fans.apply': 'Apply',

  // Dashboard
  'dash.chartTitle': 'Temperature trend · 24 h',
  'dash.noTemps': 'no temperatures in favorites',
  'dash.hottest': 'Hottest',
  'dash.hottestNote': 'share of threshold',
  'dash.sensorMissing': 'sensor unavailable',
  'dash.note.threshold': 'threshold {value} °C',
  'dash.note.rpm': 'rpm',
  'dash.note.voltage': 'voltage',
  'dash.note.power': 'power',

  // Details
  'details.temperatures': 'Temperatures',
  'details.fans': 'Fans',
  'details.voltages': 'Voltages',
  'details.power': 'Power',
  'details.sensorsCount': '{count} sensors',
  'details.rpmNote': 'rpm',
  'details.pinAdd': 'Add to dashboard',
  'details.pinRemove': 'Remove from dashboard',
  'details.pinned': 'On dashboard',
  'details.pinnedCount': '{count} selected',
  'details.empty': 'Mark sensors with the star on the left.',

  // Regulation panel
  'reg.title': 'Regulation',
  'reg.loopsCount': 'loops: {count}',
  'reg.none': 'not configured',
  'reg.empty':
    'No fan is switched to auto mode. Enable auto in the fans table and configure temperature sources.',
  'reg.gear.title': 'Regulation settings',
  'reg.regulatedBy': 'regulated by',
  'reg.over': 'above',
  'reg.under': 'below',
  'reg.thresholdTitle': 'threshold {value}°',
  'reg.targetTitle': 'target {value}%',
  'reg.stat.target': 'target',
  'reg.stat.min': 'min',
  'reg.stat.ramp': '{up}/{down} %/s',
  'reg.trend.up': '↑ rising',
  'reg.trend.down': '↓ falling',
  'reg.trend.steady': '→ steady',

  // Fan settings dialog
  'dialog.close': 'Close',
  'dialog.col.sensor': 'Temperature sensor',
  'dialog.col.threshold': 'Threshold, °C',
  'dialog.col.band': 'Band, °C',
  'dialog.removeSource': 'Remove source',
  'dialog.addSource': '+ Add source',
  'dialog.min': 'Min, %',
  'dialog.rampUp': 'Ramp up, %/s',
  'dialog.rampDown': 'Ramp down, %/s',
  'dialog.critical': 'Critical, °C',
  'dialog.hint':
    'Duty rises toward 100 % when the temperature is above the threshold, and drops to the minimum when all sources are below their thresholds. Band 0 is a step; above zero — a smooth rise inside the band.',
  'dialog.probe.running': 'Probing… (~20 s)',
  'dialog.probe.button': 'Probe channel',
  'dialog.probe.autoHint': 'Probing is available in manual mode: in auto the loop overrides the setpoint.',
  'dialog.blockedHint':
    'The channel is not controllable, so auto-regulation is unavailable. After replacing the fan, probe the channel again with this button.',
  'dialog.cancel': 'Cancel',
  'dialog.save': 'Save',
  'dialog.err.noSources': 'At least one temperature source is required; there is nothing to regulate by.',
  'dialog.err.min': 'Minimum must be 0..99 %.',
  'dialog.err.ramp': 'Ramp rates must be positive.',
  'dialog.err.sensor': 'Select a temperature sensor.',
  'dialog.err.threshold': 'Threshold for {sensor} must be 1..150 °C.',
  'dialog.err.band': 'Band cannot be negative.',
  'dialog.err.critical': 'Critical {critical} °C must be above the threshold {threshold} °C.',

  // SEL view
  'sel.title': 'BMC EVENT LOG',
  'sel.version': 'SEL version',
  'sel.entries': 'entries',
  'sel.free': 'free',
  'sel.bytes': 'bytes',
  'sel.lastEntry': 'last entry',
  'sel.cleared': 'cleared',
  'sel.bmcClock': 'BMC clock',
  'sel.bmcClockTitle': 'The BMC clock stores the host local wall time as UTC epoch',
  'sel.retry': 'Retry',
  'sel.filling': 'Filling journal… {loaded} of {total}',
  'sel.count': '{count} entries',
  'sel.clockNotSetNote': 'there are records from the BMC unset-clock era (marked *)',
  'sel.clockNotSetTitle': 'A timestamp earlier than the BMC clock was set — the time of such records is unreliable',
  'sel.showMore': 'Show more',
  'sel.refresh': 'Refresh',
  'sel.empty': 'The journal is empty',
  'sel.col.id': '№',
  'sel.col.time': 'BMC time',
  'sel.col.source': 'source',
  'sel.col.sensor': 'sensor',
  'sel.col.type': 'event type',
  'sel.col.description': 'description',
  'sel.col.data': 'data',
  'sel.starTitle': 'The BMC clock was not set — time unreliable',
  'sel.sourceTitle': 'Record generator identifier',

  // Trend chart
  'chart.toNow': 'To now',
} as const

export type MessageKey = keyof typeof en

const ru: Record<MessageKey, string> = {
  // App frame
  'tab.dashboard': 'Дашборд',
  'tab.details': 'Подробно',
  'tab.sel': 'События',
  'nav.screens': 'Экраны',
  'board.unknown': 'плата не определена',
  'health.noService': 'нет связи со службой',
  'health.ipmiDown': 'IPMI недоступен',
  'health.running': 'работает',
  'updated.at': 'обновлено {time}',
  'updated.waiting': 'ожидание данных',
  'lang.label': 'Язык интерфейса',

  // Toast notices
  'notice.pinAdded': '«{name}» добавлен на дашборд',
  'notice.pinRemoved': '«{name}» убран с дашборда',
  'notice.notSaved': 'Не сохранено: {message}',
  'notice.dutySet': 'Канал {channel}: задано {duty}%',
  'notice.dutyRejected': 'Канал {channel}: BMC отклонил запрос (0x{code})',
  'notice.channelLocked': '{header}: канал не управляется — сначала проверьте его в настройках',
  'notice.manualMode': '{header}: ручной режим, зафиксировано {duty} %',
  'notice.autoEnabled': '{header}: авторегулирование включено',
  'error.settingsNotLoaded': 'настройки ещё не загружены',

  // Fans panel
  'fans.title': 'Вентиляторы',
  'fans.note': 'каналы PWM платы',
  'fans.col.header': 'Разъём',
  'fans.col.mode': 'Режим',
  'fans.col.setpoint': 'Уставка',
  'fans.col.rpm': 'Обороты',
  'fans.col.control': 'Управление',
  'fans.mode.auto': 'авто',
  'fans.mode.manual': 'ручной',
  'fans.blocked.noFan': 'На разъёме нет вентилятора',
  'fans.blocked.notControllable': 'Вентилятор не реагирует на ШИМ (вероятно, 3-контактный)',
  'fans.probe.title': 'Проверить канал заново (~20 с)',
  'fans.probing': 'проверяем…',
  'fans.capability.noFan': 'нет вентилятора',
  'fans.capability.notControllable': 'не управляется',
  'fans.switch.toManual': 'Переключить в ручной режим',
  'fans.switch.toAuto': 'Включить авторегулирование',
  'fans.switch.blocked': '{reason}: управление недоступно',
  'fans.gear.title': 'Настройки и проверка канала',
  'fans.apply': 'Применить',

  // Dashboard
  'dash.chartTitle': 'Динамика температур · 24 ч',
  'dash.noTemps': 'нет температур в избранном',
  'dash.hottest': 'Самые горячие',
  'dash.hottestNote': 'доля от порога',
  'dash.sensorMissing': 'датчик недоступен',
  'dash.note.threshold': 'порог {value} °C',
  'dash.note.rpm': 'об/мин',
  'dash.note.voltage': 'напряжение',
  'dash.note.power': 'мощность',

  // Details
  'details.temperatures': 'Температуры',
  'details.fans': 'Вентиляторы',
  'details.voltages': 'Напряжения',
  'details.power': 'Мощность',
  'details.sensorsCount': '{count} датчиков',
  'details.rpmNote': 'обороты',
  'details.pinAdd': 'Добавить на дашборд',
  'details.pinRemove': 'Убрать с дашборда',
  'details.pinned': 'На дашборде',
  'details.pinnedCount': '{count} выбрано',
  'details.empty': 'Отметьте датчики звёздочкой слева.',

  // Regulation panel
  'reg.title': 'Регулирование',
  'reg.loopsCount': 'контуров: {count}',
  'reg.none': 'не настроено',
  'reg.empty':
    'Ни один вентилятор не переведён в авторежим. Включите авто в таблице вентиляторов и настройте источники температуры.',
  'reg.gear.title': 'Настройки регулирования',
  'reg.regulatedBy': 'регулируется по',
  'reg.over': 'выше',
  'reg.under': 'ниже',
  'reg.thresholdTitle': 'порог {value}°',
  'reg.targetTitle': 'цель {value}%',
  'reg.stat.target': 'цель',
  'reg.stat.min': 'мин',
  'reg.stat.ramp': '{up}/{down} %/с',
  'reg.trend.up': '↑ растут',
  'reg.trend.down': '↓ падают',
  'reg.trend.steady': '→ ровно',

  // Fan settings dialog
  'dialog.close': 'Закрыть',
  'dialog.col.sensor': 'Датчик температуры',
  'dialog.col.threshold': 'Порог, °C',
  'dialog.col.band': 'Полоса, °C',
  'dialog.removeSource': 'Удалить источник',
  'dialog.addSource': '+ Добавить источник',
  'dialog.min': 'Минимум, %',
  'dialog.rampUp': 'Подъём, %/с',
  'dialog.rampDown': 'Спад, %/с',
  'dialog.critical': 'Критическая, °C',
  'dialog.hint':
    'Скважность растёт к 100 %, когда температура выше порога, и опускается к минимуму, когда все источники ниже своих порогов. Полоса 0 — ступенька; больше нуля — плавный рост внутри полосы.',
  'dialog.probe.running': 'Проверяем… (~20 с)',
  'dialog.probe.button': 'Проверить канал',
  'dialog.probe.autoHint': 'Проверка доступна в ручном режиме: в авто цикл перебивает уставку.',
  'dialog.blockedHint':
    'Канал не управляется, поэтому авторегулирование недоступно. После замены вентилятора проверьте канал заново этой же кнопкой.',
  'dialog.cancel': 'Отмена',
  'dialog.save': 'Сохранить',
  'dialog.err.noSources': 'Нужен хотя бы один источник температуры, иначе регулировать не по чему.',
  'dialog.err.min': 'Минимум должен быть 0..99 %.',
  'dialog.err.ramp': 'Скорости изменения должны быть положительными.',
  'dialog.err.sensor': 'Выберите датчик температуры.',
  'dialog.err.threshold': 'Порог {sensor} должен быть 1..150 °C.',
  'dialog.err.band': 'Полоса не может быть отрицательной.',
  'dialog.err.critical': 'Критическая {critical} °C должна быть выше порога {threshold} °C.',

  // SEL view
  'sel.title': 'ЖУРНАЛ СОБЫТИЙ BMC',
  'sel.version': 'версия SEL',
  'sel.entries': 'записей',
  'sel.free': 'свободно',
  'sel.bytes': 'байт',
  'sel.lastEntry': 'последняя запись',
  'sel.cleared': 'очистка',
  'sel.bmcClock': 'часы BMC',
  'sel.bmcClockTitle': 'Часы BMC хранят локальное настенное время хоста как эпоху UTC',
  'sel.retry': 'Повторить',
  'sel.filling': 'Наполнение журнала… {loaded} из {total}',
  'sel.count': '{count} записей',
  'sel.clockNotSetNote': 'есть записи эпохи неустановленных часов BMC (отмечены *)',
  'sel.clockNotSetTitle': 'Метка времени раньше установки часов BMC — время таких записей недостоверно',
  'sel.showMore': 'Показать ещё',
  'sel.refresh': 'Обновить',
  'sel.empty': 'Журнал пуст',
  'sel.col.id': '№',
  'sel.col.time': 'время BMC',
  'sel.col.source': 'источник',
  'sel.col.sensor': 'сенсор',
  'sel.col.type': 'тип события',
  'sel.col.description': 'описание',
  'sel.col.data': 'данные',
  'sel.starTitle': 'Часы BMC не были установлены — время недостоверно',
  'sel.sourceTitle': 'Идентификатор генератора записи',

  // Trend chart
  'chart.toNow': 'К текущему моменту',
}

const STORAGE_KEY = 'fancontrol.locale'

function detect(): Locale {
  try {
    const stored = localStorage.getItem(STORAGE_KEY)
    if (stored === 'en' || stored === 'ru') return stored
  } catch {
    // private mode — the default locale below is fine
  }
  return navigator.language.toLowerCase().startsWith('ru') ? 'ru' : 'en'
}

export const locale = ref<Locale>(detect())

export function setLocale(next: Locale): void {
  locale.value = next
  try {
    localStorage.setItem(STORAGE_KEY, next)
  } catch {
    // private mode — the choice just will not persist
  }
}

/** BCP 47 tag for toLocaleTimeString and friends. */
export function localeTag(): string {
  return locale.value === 'ru' ? 'ru-RU' : 'en-GB'
}

export function t(key: MessageKey, params?: Record<string, string | number>): string {
  const text = locale.value === 'ru' ? ru[key] : en[key]
  if (!params) return text
  return text.replace(/\{(\w+)\}/g, (match, name: string) => String(params[name] ?? match))
}

// Keep the document language in sync with the selected locale.
watch(
  locale,
  (value) => {
    document.documentElement.lang = value
  },
  { immediate: true },
)