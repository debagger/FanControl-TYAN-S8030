using System.Globalization;
using FanControl.Core;

namespace FanControl.Ipmi;

/// <summary>
/// Turns SEL records into human-readable labels (AIDA64 report style).
/// <para>
/// The primary source of the label is the sensor number: event-only sensors of this board
/// have numbers 0xD0–0xDF (see SDR dump tools/sdr-dump.txt); the IPMI sensor type code
/// (Table 42-3) serves as a category hint. Event descriptions follow the observed set of
/// log records; for unknown ones — the raw event data bytes.
/// </para>
/// <para>
/// Time: the BMC clock stores the host's local wall-clock time as a UTC epoch — raw
/// seconds are formatted as UTC without arithmetic correction; adding an offset
/// would shift all labels by the time zone difference. Records earlier than 2000-03-01
/// are from the era of unset BMC clocks and are marked separately.
/// </para>
/// </summary>
public static class SelEventDecoder
{
    /// <summary>Timestamps earlier than this boundary (2000-03-01) — the BMC clock was not set.</summary>
    public const uint ClockNotSetBeforeSeconds = 951782400;

    /// <summary>IPMI v2.0 sensor type codes, Table 42-3 (observed and closest native).</summary>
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
        _ => $"type 0x{sensorType:X2}",
    };

    /// <summary>
    /// Record source: generator ID. 0x20 — the BMC address (cross-checked with Get Device ID);
    /// other generators are shown in the same hexadecimal form as in the AIDA64 report
    /// ("0041" — events entered by system software).
    /// </summary>
    public static string SourceName(byte generatorId) =>
        generatorId == 0x20 ? "BMC" : generatorId.ToString("X4");

    /// <summary>
    /// Names of event-only sensors of this board (numbers 0xD0–0xDF per the SDR dump).
    /// Analog sensors (fans, temperatures) have numbers outside this range;
    /// for them the label is built from type and number.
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
    /// Sensor label of the record: the event-only sensor name, a human-readable name from the
    /// live CIM sensor snapshot, or type and number.
    /// </summary>
    public static string SensorName(SelRecord record, SensorReading? reading = null)
    {
        // OEM-type records (not 0x02) have an OEM field layout: the standard parse
        // does not apply — label by record type, data raw.
        if (record.RecordType != 0x02)
            return $"OEM record 0x{record.RecordType:X2}";

        var eventOnly = EventOnlySensorName(record.SensorNumber);
        if (eventOnly is not null)
            return eventOnly;

        if (reading is not null)
            return PrettySensorName(reading.Name);

        return $"{SensorTypeName(record.SensorType)} 0x{record.SensorNumber:X2}";
    }

    /// <summary>
    /// Human-readable form of the sensor name: the same cleanup as in the web layer
    /// (drop "(x.y.z)", drop the "_Value" suffix, underscores to spaces).
    /// Duplicating the rule with `web/src` is intentional: the layers do not depend on each other.
    /// </summary>
    public static string PrettySensorName(string name)
    {
        var cut = name.IndexOf('(');
        var baseName = (cut < 0 ? name : name[..cut]).Trim();
        if (baseName.EndsWith("_Value", StringComparison.Ordinal))
            baseName = baseName[..^"_Value".Length];
        return baseName.Replace('_', ' ');
    }

    /// <summary>Human-readable event description; for unknown ones — the raw data bytes.</summary>
    /// <remarks>
    /// Event class — bits 6:0 of the direction/type byte (01h threshold, 6Fh sensor-specific,
    /// 02h–0Ch discrete, 70h–7Fh OEM; cross-checked with the stonegroup KB).
    /// Threshold offset — data byte 1, bits 3:0 (DMTF DSP0244, table 33); offset
    /// 09h "upper critical, rising" was cross-checked with the AIDA64 report ("Hc Crit Thresh")
    /// and with the readings in data bytes 2–3 (49–50 °C — MB_Air_Inlet threshold 50 °C).
    /// The "sensor number + data 1 → state" mappings for sensor-specific events
    /// follow the standard IPMI offsets and the observed log records; the S0/G2
    /// (0xD3, 0x05) and SEL_Status (0xD1, 0x02) states are preliminary and await cross-check with AIDA64.
    /// </remarks>
    public static string EventDescription(SelRecord record, SensorReading? reading = null)
    {
        // OEM record types: the field layout is defined by the manufacturer, the standard
        // parse does not apply — data raw.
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
            case 0xD3: // ACPI_Power_State (preliminary — cross-check with AIDA64)
                return DescribeAcpi(record);
            case 0xD1: // SEL_Status (preliminary — cross-check with AIDA64)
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
            0x00 => deassertion ? "power button released" : "power button pressed",
            0x01 => deassertion ? "sleep button released" : "sleep button pressed",
            0x02 => deassertion ? "reset button released" : "reset button pressed",
            _ => RawEvent(record),
        };
    }

    private static string DescribePowerUnit(SelRecord record)
    {
        var deassertion = record.IsDeassertion;
        return record.Data1 switch
        {
            0x00 => "power down",
            0x01 => "power cycle",
            0x04 => deassertion ? "AC power restored" : "AC power lost",
            _ => RawEvent(record),
        };
    }

    private static string DescribeAcpi(SelRecord record) => record.Data1 switch
    {
        0x00 => "working state S0/G0",
        // 05h — power off; AIDA64 labels this state "S5/G2 soft-off".
        0x05 => "off state S4/S5 (soft-off)",
        _ => RawEvent(record),
    };

    private static string DescribeSelStatus(SelRecord record) => record.Data1 switch
    {
        0x00 => "event logging enabled",
        0x02 => "event logging disabled",
        _ => RawEvent(record),
    };

    /// <summary>OS boot events (sensor type 1Fh); offsets — DMTF DSP0244, section 5.17.</summary>
    private static string DescribeOsBoot(SelRecord record) => (record.Data1 & 0x0F) switch
    {
        0x00 => "boot completed (A:)",
        0x01 => "boot completed (C:)",
        0x02 => "boot completed (PXE)",
        0x03 => "boot completed (diagnostic)",
        _ => RawEvent(record),
    };

    /// <summary>
    /// Threshold events (class 01h): threshold offset — bits 3:0 of data byte 1;
    /// state — from bit 7 of the direction/type byte. Offset table — DMTF DSP0244.
    /// The threshold value comes from the live CIM sensor snapshot (critical upper/lower);
    /// for other thresholds the value is absent from the snapshot — text without a value.
    /// </summary>
    private static string DescribeThreshold(SelRecord record, SensorReading? reading)
    {
        var offset = record.Data1 & 0x0F;
        var state = record.IsDeassertion ? "cleared" : "triggered";

        var name = offset switch
        {
            0x00 or 0x01 => "lower non-critical threshold",
            0x02 or 0x03 => "lower critical threshold",
            0x04 or 0x05 => "lower non-recoverable threshold",
            0x06 or 0x07 => "upper non-critical threshold",
            0x08 or 0x09 => "upper critical threshold",
            0x0A or 0x0B => "upper non-recoverable threshold",
            _ => null,
        };

        if (name is null)
            return $"threshold event 0x{offset:X2} — {state}";

        var threshold = offset is 0x08 or 0x09 ? reading?.CriticalHigh
            : offset is 0x02 or 0x03 ? reading?.CriticalLow
            : null;

        var value = threshold is { } t && reading is { } r ? $" ({t:0.#} {r.Unit})" : string.Empty;
        return $"{name}{value} — {state}";
    }

    private static string RawEvent(SelRecord record) =>
        $"event {record.Data1:X2} {record.Data2:X2} {record.Data3:X2}";

    /// <summary>The BMC clock was not set (year 2000 epoch in the log).</summary>
    public static bool IsClockNotSet(uint timestampSeconds) => timestampSeconds < ClockNotSetBeforeSeconds;

    /// <summary>
    /// Timestamp as a local wall-clock reading: raw BMC seconds are formatted as UTC
    /// without arithmetic correction (see the class remarks).
    /// </summary>
    public static string FormatTimestamp(uint timestampSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(timestampSeconds)
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}