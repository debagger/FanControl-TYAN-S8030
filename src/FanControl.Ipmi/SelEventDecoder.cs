using System.Globalization;
using FanControl.Core;

namespace FanControl.Ipmi;

/// <summary>
/// Превращает записи SEL в человекочитаемые подписи (стиль отчёта AIDA64).
/// <para>
/// Основной источник подписи — номер сенсора: event-only сенсоры этой платы имеют
/// номера 0xD0–0xDF (см. SDR-дамп tools/sdr-dump.txt); код типа сенсора IPMI
/// (Table 42-3) служит подсказкой категории. Описания событий — по наблюдённому
/// набору записей журнала; для неизвестных — исходные байты данных события.
/// </para>
/// <para>
/// Время: часы BMC хранят локальное настенное время хоста как эпоху UTC — сырые
/// секунды форматируются как UTC без арифметической поправки; прибавление смещения
/// сдвинуло бы все метки на разницу часовых поясов. Записи раньше 2000-03-01 —
/// эпоха неустановленных часов BMC и помечаются отдельно.
/// </para>
/// </summary>
public static class SelEventDecoder
{
    /// <summary>Метки времени раньше этой границы (2000-03-01) — часы BMC не были установлены.</summary>
    public const uint ClockNotSetBeforeSeconds = 951782400;

    /// <summary>Коды типов сенсоров IPMI v2.0, Table 42-3 (наблюдаемые и ближайшие родные).</summary>
    public static string SensorTypeName(byte sensorType) => sensorType switch
    {
        0x01 => "Temperature",
        0x02 => "Voltage",
        0x03 => "Current",
        0x04 => "Fan",
        0x08 => "Power Supply",
        0x09 => "Power Unit",
        0x0C => "Memory",
        0x10 => "Event Logging Disabled",
        0x12 => "System Event",
        0x13 => "Critical Interrupt",
        0x14 => "Button/Switch",
        0x1F => "OS Boot",
        0x20 => "OS Critical Stop",
        0x22 => "System ACPI Power State",
        _ => $"тип 0x{sensorType:X2}",
    };

    /// <summary>
    /// Источник записи: идентификатор генератора. 0x20 — адрес BMC (сверен с Get Device ID);
    /// прочие генераторы показываются тем же шестнадцатеричным видом, что и в отчёте AIDA64
    /// («0041» — события, внесённые системным ПО).
    /// </summary>
    public static string SourceName(byte generatorId) =>
        generatorId == 0x20 ? "BMC" : generatorId.ToString("X4");

    /// <summary>
    /// Имена event-only сенсоров этой платы (номера 0xD0–0xDF по SDR-дампу).
    /// Аналоговые сенсоры (вентиляторы, температуры) имеют номера вне этого диапазона;
    /// для них подпись строится из типа и номера.
    /// </summary>
    public static string? EventOnlySensorName(byte sensorNumber) => sensorNumber switch
    {
        0xD0 => "IPMI_Watchdog",
        0xD1 => "SEL_Status",
        0xD2 => "System_Event",
        0xD3 => "ACPI_Power_State",
        0xD4 => "Button_Status",
        0xD5 => "NMI_Button_Status",
        0xD6 => "Firmware_Status",
        0xD7 => "Firmware_Change",
        0xD8 => "Pwr_Unit_Status",
        0xD9 => "IPMI_Power_Off",
        0xDA => "IPMI_Power_On",
        0xDB => "IPMI_Power_Cycle",
        0xDC => "IPMI_Power_Reset",
        0xDD => "IPMI_Power_Diag",
        0xDE => "IPMI_Power_Soft",
        0xDF => "POST_End",
        _ => null,
    };

    /// <summary>
    /// Подпись сенсора записи: имя event-only сенсора, человекочитаемое имя из живого
    /// снимка CIM-датчиков либо тип и номер.
    /// </summary>
    public static string SensorName(SelRecord record, SensorReading? reading = null)
    {
        // Записи OEM-типов (не 0x02) имеют OEM-разметку полей: стандартный разбор
        // к ним неприменим — подпись по типу записи, данные исходно.
        if (record.RecordType != 0x02)
            return $"OEM-запись 0x{record.RecordType:X2}";

        var eventOnly = EventOnlySensorName(record.SensorNumber);
        if (eventOnly is not null)
            return eventOnly;

        if (reading is not null)
            return PrettySensorName(reading.Name);

        return $"{SensorTypeName(record.SensorType)} 0x{record.SensorNumber:X2}";
    }

    /// <summary>
    /// Человекочитаемая форма имени сенсора: та же очистка, что и в веб-слое
    /// (отбросить «(x.y.z)», отбросить хвост «_Value», подчёркивания в пробелы).
    /// Дублирование правила с `web/src` — намеренное: слои не зависят друг от друга.
    /// </summary>
    public static string PrettySensorName(string name)
    {
        var cut = name.IndexOf('(');
        var baseName = (cut < 0 ? name : name[..cut]).Trim();
        if (baseName.EndsWith("_Value", StringComparison.Ordinal))
            baseName = baseName[..^"_Value".Length];
        return baseName.Replace('_', ' ');
    }

    /// <summary>Человекочитаемое описание события; для неизвестных — исходные байты данных.</summary>
    /// <remarks>
    /// Класс события — биты 6:0 байта направления/типа (01h — пороговое, 6Fh — датчик-
    /// специфичное, 02h–0Ch — дискретное, 70h–7Fh — OEM; сверено со stonegroup KB).
    /// Пороговое смещение — байт данных 1, биты 3:0 (DMTF DSP0244, таблица 33); смещение
    /// 09h «верхний критический, рост» сверено с отчётом AIDA64 («Hc Crit Thresh») и с
    /// показаниями в байтах данных 2–3 (49–50 °C — порог MB_Air_Inlet 50 °C).
    /// Соответствия «номер сенсора + данные 1 → состояние» для датчик-специфичных событий
    /// взяты по стандартным смещениям IPMI и наблюдённым записям журнала; состояния S0/G2
    /// (0xD3, 0x05) и SEL_Status (0xD1, 0x02) — предварительные, подлежат сверке с AIDA64.
    /// </remarks>
    public static string EventDescription(SelRecord record, SensorReading? reading = null)
    {
        // OEM-типы записей: разметка полей определена производителем, стандартный
        // разбор неприменим — данные исходно.
        if (record.RecordType != 0x02)
            return RawEvent(record);

        var eventClass = record.EventDirectionType & 0x7F;

        if (eventClass == 0x01)
            return DescribeThreshold(record, reading);

        switch (record.SensorNumber)
        {
            case 0xD4: // Button_Status
                return DescribeButton(record);
            case 0xD8: // Pwr_Unit_Status
                return DescribePowerUnit(record);
            case 0xD3: // ACPI_Power_State (предварительно — сверить с AIDA64)
                return DescribeAcpi(record);
            case 0xD1: // SEL_Status (предварительно — сверить с AIDA64)
                return DescribeSelStatus(record);
        }

        if (record.SensorType == 0x1F)
            return DescribeOsBoot(record);

        return RawEvent(record);
    }

    private static string DescribeButton(SelRecord record)
    {
        var deassertion = record.IsDeassertion;
        return record.Data1 switch
        {
            0x00 => deassertion ? "кнопка питания отпущена" : "кнопка питания нажата",
            0x01 => deassertion ? "кнопка сна отпущена" : "кнопка сна нажата",
            0x02 => deassertion ? "кнопка сброса отпущена" : "кнопка сброса нажата",
            _ => RawEvent(record),
        };
    }

    private static string DescribePowerUnit(SelRecord record)
    {
        var deassertion = record.IsDeassertion;
        return record.Data1 switch
        {
            0x00 => "выключение питания",
            0x01 => "цикл питания",
            0x04 => deassertion ? "восстановление питания AC" : "пропадание питания AC",
            _ => RawEvent(record),
        };
    }

    private static string DescribeAcpi(SelRecord record) => record.Data1 switch
    {
        0x00 => "рабочее состояние S0/G0",
        // 05h — выключенное питание; AIDA64 подписывает это состояние «S5/G2 soft-off».
        0x05 => "выключенное состояние S4/S5 (soft-off)",
        _ => RawEvent(record),
    };

    private static string DescribeSelStatus(SelRecord record) => record.Data1 switch
    {
        0x00 => "журналирование событий включено",
        0x02 => "журналирование событий отключено",
        _ => RawEvent(record),
    };

    /// <summary>События загрузки ОС (тип сенсора 1Fh); смещения — DMTF DSP0244, раздел 5.17.</summary>
    private static string DescribeOsBoot(SelRecord record) => (record.Data1 & 0x0F) switch
    {
        0x00 => "загрузка завершена (A:)",
        0x01 => "загрузка завершена (C:)",
        0x02 => "загрузка завершена (PXE)",
        0x03 => "загрузка завершена (диагностическая)",
        _ => RawEvent(record),
    };

    /// <summary>
    /// Пороговые события (класс 01h): смещение порога — биты 3:0 байта данных 1;
    /// состояние — по биту 7 байта направления/типа. Таблица смещений — DMTF DSP0244.
    /// Значение порога — из живого снимка CIM-датчиков (критический верхний/нижний);
    /// для прочих порогов значение в снимке отсутствует — текст без значения.
    /// </summary>
    private static string DescribeThreshold(SelRecord record, SensorReading? reading)
    {
        var offset = record.Data1 & 0x0F;
        var state = record.IsDeassertion ? "снят" : "сработал";

        var name = offset switch
        {
            0x00 or 0x01 => "нижний некритический порог",
            0x02 or 0x03 => "нижний критический порог",
            0x04 or 0x05 => "нижний авариный порог",
            0x06 or 0x07 => "верхний некритический порог",
            0x08 or 0x09 => "верхний критический порог",
            0x0A or 0x0B => "верхний авариный порог",
            _ => null,
        };

        if (name is null)
            return $"пороговое событие 0x{offset:X2} — {state}";

        var threshold = offset is 0x08 or 0x09 ? reading?.CriticalHigh
            : offset is 0x02 or 0x03 ? reading?.CriticalLow
            : null;

        var value = threshold is { } t && reading is { } r ? $" ({t:0.#} {r.Unit})" : string.Empty;
        return $"{name}{value} — {state}";
    }

    private static string RawEvent(SelRecord record) =>
        $"событие {record.Data1:X2} {record.Data2:X2} {record.Data3:X2}";

    /// <summary>Часы BMC не были установлены (эпоха 2000 года в журнале).</summary>
    public static bool IsClockNotSet(uint timestampSeconds) => timestampSeconds < ClockNotSetBeforeSeconds;

    /// <summary>
    /// Метка времени как локальное настенное чтение: сырые секунды BMC форматируются как UTC
    /// без арифметической поправки (см. замечания класса).
    /// </summary>
    public static string FormatTimestamp(uint timestampSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(timestampSeconds)
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}