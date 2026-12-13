using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service.Tests;

/// <summary>
/// BMC event log (SEL): record parsing, decoding, and journal traversal.
/// Test samples are real records from the live board (probe dump
/// tools/sel-probe-output.txt), including the era of unset BMC clocks.
/// </summary>
public sealed class SelTests
{
    /// <summary>Builds a 16-byte system event record from fields (layout — verified).</summary>
    private static byte[] RecordBytes(
        ushort recordId,
        uint timestampSeconds,
        byte sensorType,
        byte sensorNumber,
        byte directionType,
        byte data1,
        byte data2 = 0xFF,
        byte data3 = 0xFF) =>
    [
        (byte)(recordId & 0xFF), (byte)(recordId >> 8), 0x02,
        (byte)(timestampSeconds & 0xFF), (byte)(timestampSeconds >> 8),
        (byte)(timestampSeconds >> 16), (byte)(timestampSeconds >> 24),
        0x20, 0x00, 0x04, sensorType, sensorNumber, directionType, data1, data2, data3,
    ];

    // Real journal records (measured 2026-12-07):
    // #1 SEL_Status 2026-07-08 07:18:08, data 02 FF FF (AIDA: "SEL Disabled")
    private static readonly SelRecord RealSelStatus = SelRecord.Parse(
        RecordBytes(0x0001, 1783495088, 0x10, 0xD1, 0x6F, 0x02), 0);

    // #2 ACPI_Power_State, data 05 FF FF (AIDA: "S0/G2 soft-off")
    private static readonly SelRecord RealAcpi = SelRecord.Parse(
        RecordBytes(0x0002, 1783495104, 0x22, 0xD3, 0x6F, 0x05), 0);

    // #3 Pwr_Unit_Status, year 2000 epoch, deassertion (bit 7 of direction byte = 1), data 04 FF FF
    private static readonly SelRecord RealPwrUnitDeassertion = SelRecord.Parse(
        RecordBytes(0x0003, 946684824, 0x09, 0xD8, 0xEF, 0x04), 0);

    // #8 Button_Status, data 00 FF FF
    private static readonly SelRecord RealButton = SelRecord.Parse(
        RecordBytes(0x0008, 946684834, 0x14, 0xD4, 0x6F, 0x00), 0);

    // Last journal record: analog sensor (type 0x01, number 0x32 — MB_Air_Inlet per SDR)
    private static readonly SelRecord RealAnalog = SelRecord.Parse(
        RecordBytes(0x078C, 1796621573, 0x01, 0x32, 0x81, 0x59, 0x31, 0x32), 0);

    [Fact]
    public void ParsesRealSelStatusRecord()
    {
        var record = RealSelStatus;

        Assert.Equal((ushort)0x0001, record.RecordId);
        Assert.Equal((byte)0x02, record.RecordType);
        Assert.Equal(1783495088u, record.TimestampSeconds);
        Assert.Equal((byte)0x20, record.GeneratorId);
        Assert.Equal((byte)0x00, record.Reserved);
        Assert.Equal((byte)0x04, record.EventMessageRevision);
        Assert.Equal((byte)0x10, record.SensorType);
        Assert.Equal((byte)0xD1, record.SensorNumber);
        Assert.Equal((byte)0x6F, record.EventDirectionType);
        Assert.False(record.IsDeassertion);
        Assert.Equal("02 FF FF", record.RawEventData);
    }

    [Fact]
    public void DecodesEventOnlySensorsByName()
    {
        Assert.Equal("SEL_Status", SelEventDecoder.SensorName(RealSelStatus));
        Assert.Equal("ACPI_Power_State", SelEventDecoder.SensorName(RealAcpi));
        Assert.Equal("Pwr_Unit_Status", SelEventDecoder.SensorName(RealPwrUnitDeassertion));
        Assert.Equal("Button_Status", SelEventDecoder.SensorName(RealButton));
    }

    [Fact]
    public void AnalogSensorFallsBackToTypeNameAndNumber()
    {
        // Analog sensors (fans, temperatures) are not in the event-only table.
        Assert.Equal("Temperature 0x32", SelEventDecoder.SensorName(RealAnalog));
    }

    [Fact]
    public void DescribesKnownEvents()
    {
        Assert.Equal("event logging disabled", SelEventDecoder.EventDescription(RealSelStatus));
        Assert.Equal("off state S4/S5 (soft-off)", SelEventDecoder.EventDescription(RealAcpi));
        Assert.Equal("power button pressed", SelEventDecoder.EventDescription(RealButton));
    }

    [Fact]
    public void ThresholdEventsDecodeOffsetAndState()
    {
        // Record #1932 (MB_Air_Inlet): offset 09h — upper critical threshold,
        // deassertion; in the AIDA64 report this pair is shown as "Hi Crit Thresh" /
        // "HiC Thresh OK now"; data bytes 2–3 (31 32 = 49–50 °C) match
        // the readings at the 50 °C threshold.
        Assert.Equal("upper critical threshold — cleared", SelEventDecoder.EventDescription(RealAnalog));

        var asserted = SelRecord.Parse(RecordBytes(0x078B, 1796621570, 0x01, 0x32, 0x01, 0x59), 0);
        Assert.Equal("upper critical threshold — triggered", SelEventDecoder.EventDescription(asserted));

        var unknownOffset = SelRecord.Parse(RecordBytes(0x078A, 1796621560, 0x01, 0x32, 0x01, 0x0E), 0);
        Assert.Equal("threshold event 0x0E — triggered", SelEventDecoder.EventDescription(unknownOffset));
    }

    [Fact]
    public void PrettySensorNameMatchesWebRule()
    {
        Assert.Equal("P0 UMC1 CH B0", SelEventDecoder.PrettySensorName("P0_UMC1_CH_B0(1.0.17)"));
        Assert.Equal("CPU Tctl", SelEventDecoder.PrettySensorName("CPU_Tctl_Value(1.0.32)"));
        Assert.Equal("MB Air Inlet", SelEventDecoder.PrettySensorName("MB_Air_Inlet"));
    }

    [Fact]
    public void SensorNameUsesLiveReadingWhenPresent()
    {
        var reading = Reading("P0_UMC1_CH_B0(1.0.17)", 0x32);
        Assert.Equal("P0 UMC1 CH B0", SelEventDecoder.SensorName(RealAnalog, reading));

        // No snapshot — fallback form by type and number.
        Assert.Equal("Temperature 0x32", SelEventDecoder.SensorName(RealAnalog));

        // The event-only sensor is absent from the snapshot; the built-in name is kept.
        Assert.Equal("Button_Status",
            SelEventDecoder.SensorName(RealButton, Reading("Button_Status(3.0.212)", 0xD4)));
    }

    [Fact]
    public void ThresholdDescriptionCarriesThresholdValue()
    {
        var hot = Reading("MB_Air_Inlet(2.0.50)", 0x32, criticalHigh: 50);
        Assert.Equal("upper critical threshold (50 °C) — cleared",
            SelEventDecoder.EventDescription(RealAnalog, hot));

        var asserted = SelRecord.Parse(RecordBytes(0x078B, 1796621570, 0x01, 0x32, 0x01, 0x59), 0);
        Assert.Equal("upper critical threshold (50 °C) — triggered",
            SelEventDecoder.EventDescription(asserted, hot));

        var low = SelRecord.Parse(RecordBytes(0x078A, 1796621560, 0x01, 0x32, 0x01, 0x02), 0);
        var cold = Reading("DIMM_MOSFET_1(2.0.33)", 0x32, criticalLow: 10);
        Assert.Equal("lower critical threshold (10 °C) — triggered",
            SelEventDecoder.EventDescription(low, cold));

        // The threshold is absent from the snapshot — text without a value.
        Assert.Equal("upper critical threshold — cleared",
            SelEventDecoder.EventDescription(RealAnalog, Reading("MB_Air_Inlet(2.0.50)", 0x32)));
    }

    private static SensorReading Reading(
        string name, int sensorNumber, double? criticalHigh = null, double? criticalLow = null, string unit = "°C") =>
        new()
        {
            Id = name,
            Name = name,
            Kind = SensorKind.Temperature,
            Value = 45,
            Unit = unit,
            CriticalHigh = criticalHigh,
            CriticalLow = criticalLow,
            SensorNumber = sensorNumber,
        };

    [Fact]
    public void SourceNameMapsGenerator()
    {
        // 0x20 — the BMC address (cross-checked with Get Device ID); other generators —
        // in hexadecimal form, as in the AIDA64 report ("0041").
        Assert.Equal("BMC", SelEventDecoder.SourceName(0x20));
        Assert.Equal("0041", SelEventDecoder.SourceName(0x41));
    }

    [Fact]
    public void OsBootEventsDecode()
    {
        Assert.Equal("OS Boot", SelEventDecoder.SensorTypeName(0x1F));
        Assert.Equal("OS Critical Stop", SelEventDecoder.SensorTypeName(0x20));

        var boot = SelRecord.Parse(RecordBytes(0x018E, 1796313922, 0x1F, 0x01, 0x6F, 0x01), 0);
        Assert.Equal("boot completed (C:)", SelEventDecoder.EventDescription(boot));
    }

    [Fact]
    public void NonSystemRecordFallsBackToRaw()
    {
        // OEM-type records (not 0x02) have an OEM layout: the standard parse does not apply.
        var bytes = RecordBytes(0x0190, 1796314223, 0x12, 0x02, 0x6F, 0x03);
        bytes[2] = 0xC0;
        var oem = SelRecord.Parse(bytes, 0);

        Assert.StartsWith("OEM record", SelEventDecoder.SensorName(oem));
        Assert.Equal("event 03 FF FF", SelEventDecoder.EventDescription(oem));
    }

    [Fact]
    public void DeassertionBitChangesButtonWording()
    {
        var released = SelRecord.Parse(RecordBytes(0x0009, 946684834, 0x14, 0xD4, 0xEF, 0x00), 0);
        Assert.True(released.IsDeassertion);
        Assert.Equal("power button released", SelEventDecoder.EventDescription(released));
    }

    [Fact]
    public void UnknownSensorFallsBackToRawEventData()
    {
        var unknown = SelRecord.Parse(RecordBytes(0x000A, 1783495104, 0x22, 0xD3, 0x6F, 0x77), 0);
        Assert.Equal("event 77 FF FF", SelEventDecoder.EventDescription(unknown));
    }

    [Fact]
    public void TimestampsAreFormattedAsUtcWallClockWithoutShift()
    {
        // The BMC clock stores local wall-clock time as a UTC epoch: format as UTC
        // without arithmetic correction — adding an offset would shift labels by 5 hours.
        Assert.Equal("2026-12-07 05:32:53", SelEventDecoder.FormatTimestamp(1796621573));
        Assert.Equal("2000-01-01 00:00:24", SelEventDecoder.FormatTimestamp(946684824));
    }

    [Fact]
    public void ClockNotSetEpochIsDetected()
    {
        Assert.True(SelEventDecoder.IsClockNotSet(946684824));    // 2000-01-01
        Assert.False(SelEventDecoder.IsClockNotSet(1783495088));  // 2026-07-08
        Assert.False(SelEventDecoder.IsClockNotSet(SelEventDecoder.ClockNotSetBeforeSeconds));
    }

    [Fact]
    public void SensorTypeNamesFollowIpmiTable()
    {
        Assert.Equal("Event Logging Disabled", SelEventDecoder.SensorTypeName(0x10));
        Assert.Equal("System ACPI Power State", SelEventDecoder.SensorTypeName(0x22));
        Assert.Equal("Button/Switch", SelEventDecoder.SensorTypeName(0x14));
        Assert.Equal("Power Unit", SelEventDecoder.SensorTypeName(0x09));
        Assert.Equal("type 0xFF", SelEventDecoder.SensorTypeName(0xFF));
    }

    [Fact]
    public void GetSelInfoParsesLivePayload()
    {
        // Exact Get SEL Info response from the live board (measured 2026-12-07).
        var response = new IpmiResponse(0x00, [0x51, 0x8C, 0x07, 0x06, 0x78, 0x05, 0x45, 0x16, 0x6B, 0xB0, 0xF9, 0x4D, 0x6A, 0x0F]);

        var info = SelInfo.Parse(response);

        Assert.NotNull(info);
        Assert.Equal((byte)0x51, info!.Version);
        Assert.Equal((ushort)1932, info.EntryCount);
        Assert.Equal((ushort)30726, info.FreeSpaceBytes);
        Assert.Equal(1796621573u, info.LastAddTimeSeconds);
        Assert.Equal(1783495088u, info.LastDeleteTimeSeconds);
        Assert.Equal((byte)0x0F, info.OperationSupport);
    }

    [Fact]
    public void GetSelTimeParsesLivePayload()
    {
        var response = new IpmiResponse(0x00, [0x92, 0x7E, 0x16, 0x6B]);
        var time = (uint)response.Data[0] | ((uint)response.Data[1] << 8) | ((uint)response.Data[2] << 16) | ((uint)response.Data[3] << 24);
        Assert.Equal(1796636306u, time);
    }

    [Fact]
    public void ReadRecordsWalksChainAndStopsAtEnd()
    {
        var transport = new FakeTransport();
        // Record #1, next — #2; record #2, next — end of journal.
        transport.EnqueueRecord(0x0001, 0x0002, 1783495088, 0x10, 0xD1, 0x6F, 0x02);
        transport.EnqueueRecord(0x0002, IpmiSelReader.LastRecordId, 1783495104, 0x22, 0xD3, 0x6F, 0x05);

        var reader = new IpmiSelReader(transport);
        var result = reader.ReadRecords(IpmiSelReader.FirstRecordId, 100);

        Assert.True(result.IsSuccess);
        Assert.True(result.AtEnd);
        Assert.Equal(2, result.Records.Count);
        Assert.Equal((ushort)1, result.Records[0].RecordId);
        Assert.Equal((ushort)2, result.Records[1].RecordId);

        // Verified request layout: reservation(2)=0000 + record ID(2) + offset(1)=0 + count(1)=FF.
        Assert.Equal([0x00, 0x00, 0x00, 0x00, 0x00, 0xFF], transport.Requests[0]);
        Assert.Equal([0x00, 0x00, 0x02, 0x00, 0x00, 0xFF], transport.Requests[1]);
    }

    [Fact]
    public void ReadRecordsStopsAtMaxCount()
    {
        var transport = new FakeTransport();
        transport.EnqueueRecord(0x0001, 0x0002, 1783495088, 0x10, 0xD1, 0x6F, 0x02);
        transport.EnqueueRecord(0x0002, 0x0003, 1783495104, 0x22, 0xD3, 0x6F, 0x05);
        transport.EnqueueRecord(0x0003, IpmiSelReader.LastRecordId, 1783495120, 0x09, 0xD8, 0x6F, 0x00);

        var reader = new IpmiSelReader(transport);
        var result = reader.ReadRecords(IpmiSelReader.FirstRecordId, 2);

        Assert.True(result.IsSuccess);
        Assert.False(result.AtEnd);
        Assert.Equal(2, result.Records.Count);
        Assert.Equal((ushort)3, result.NextRecordId); // continuation starts at record three
    }

    [Fact]
    public void ReadRecordsPropagatesCompletionCode()
    {
        var transport = new FakeTransport();
        transport.Enqueue(new IpmiResponse(0xC9, []));

        var reader = new IpmiSelReader(transport);
        var result = reader.ReadRecords(IpmiSelReader.FirstRecordId, 10);

        Assert.False(result.IsSuccess);
        Assert.Empty(result.Records);
        Assert.Equal((byte)0xC9, result.CompletionCode);
    }

    /// <summary>Fake transport: pre-loaded responses and a request journal.</summary>
    private sealed class FakeTransport : IIpmiTransport
    {
        private readonly Queue<IpmiResponse> _responses = new();

        public List<byte[]> Requests { get; } = [];

        public void Enqueue(IpmiResponse response) => _responses.Enqueue(response);

        /// <summary>
        /// Queues a Get SEL Entry response: next-record ID (2 bytes) + 16 record bytes.
        /// </summary>
        public void EnqueueRecord(ushort recordId, ushort nextRecordId, uint timestampSeconds, byte sensorType, byte sensorNumber, byte directionType, byte data1)
        {
            var record = RecordBytes(recordId, timestampSeconds, sensorType, sensorNumber, directionType, data1);
            _responses.Enqueue(new IpmiResponse(0x00, [(byte)(nextRecordId & 0xFF), (byte)(nextRecordId >> 8), .. record]));
        }

        public IpmiResponse Send(byte netFunction, byte command, byte[]? requestData = null)
        {
            if (requestData is not null) Requests.Add(requestData);
            return _responses.Count > 0 ? _responses.Dequeue() : new IpmiResponse(0xFF, []);
        }

        public void Dispose() { }
    }
}