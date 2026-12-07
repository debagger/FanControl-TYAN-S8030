using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service.Tests;

/// <summary>
/// Журнал событий BMC (SEL): разбор записей, декодирование и обход журнала.
/// Тестовые примеры — реальные записи с живой платы (выгрузка зондов
/// tools/sel-probe-output.txt), включая эпоху неустановленных часов BMC.
/// </summary>
public sealed class SelTests
{
    /// <summary>Собирает 16-байтную запись системного события по полям (разметка — проверенная).</summary>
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

    // Реальные записи журнала (замер 2026-12-07):
    // №1 SEL_Status 2026-07-08 07:18:08, данные 02 FF FF (AIDA: «SEL Disabled»)
    private static readonly SelRecord RealSelStatus = SelRecord.Parse(
        RecordBytes(0x0001, 1783495088, 0x10, 0xD1, 0x6F, 0x02), 0);

    // №2 ACPI_Power_State, данные 05 FF FF (AIDA: «S0/G2 soft-off»)
    private static readonly SelRecord RealAcpi = SelRecord.Parse(
        RecordBytes(0x0002, 1783495104, 0x22, 0xD3, 0x6F, 0x05), 0);

    // №3 Pwr_Unit_Status, эпоха 2000 года, снятие (бит 7 байта направления = 1), данные 04 FF FF
    private static readonly SelRecord RealPwrUnitDeassertion = SelRecord.Parse(
        RecordBytes(0x0003, 946684824, 0x09, 0xD8, 0xEF, 0x04), 0);

    // №8 Button_Status, данные 00 FF FF
    private static readonly SelRecord RealButton = SelRecord.Parse(
        RecordBytes(0x0008, 946684834, 0x14, 0xD4, 0x6F, 0x00), 0);

    // Последняя запись журнала: аналоговый сенсор (тип 0x01, номер 0x32 — MB_Air_Inlet по SDR)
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
        // Аналоговые сенсоры (вентиляторы, температуры) в таблицу event-only не входят.
        Assert.Equal("Temperature 0x32", SelEventDecoder.SensorName(RealAnalog));
    }

    [Fact]
    public void DescribesKnownEvents()
    {
        Assert.Equal("журналирование событий отключено", SelEventDecoder.EventDescription(RealSelStatus));
        Assert.Equal("выключенное состояние S4/S5 (soft-off)", SelEventDecoder.EventDescription(RealAcpi));
        Assert.Equal("кнопка питания нажата", SelEventDecoder.EventDescription(RealButton));
    }

    [Fact]
    public void ThresholdEventsDecodeOffsetAndState()
    {
        // Запись №1932 (MB_Air_Inlet): смещение 09h — верхний критический порог,
        // снятие; в отчёте AIDA64 эта пара показана как «Hi Crit Thresh» /
        // «HiC Thresh OK now»; байты данных 2–3 (31 32 = 49–50 °C) совпадают
        // с показаниями у порога 50 °C.
        Assert.Equal("верхний критический порог — снят", SelEventDecoder.EventDescription(RealAnalog));

        var asserted = SelRecord.Parse(RecordBytes(0x078B, 1796621570, 0x01, 0x32, 0x01, 0x59), 0);
        Assert.Equal("верхний критический порог — сработал", SelEventDecoder.EventDescription(asserted));

        var unknownOffset = SelRecord.Parse(RecordBytes(0x078A, 1796621560, 0x01, 0x32, 0x01, 0x0E), 0);
        Assert.Equal("пороговое событие 0x0E — сработал", SelEventDecoder.EventDescription(unknownOffset));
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

        // Снимка нет — запасной вид по типу и номеру.
        Assert.Equal("Temperature 0x32", SelEventDecoder.SensorName(RealAnalog));

        // Event-only сенсоров в снимке нет; встроенное имя сохраняется.
        Assert.Equal("Button_Status",
            SelEventDecoder.SensorName(RealButton, Reading("Button_Status(3.0.212)", 0xD4)));
    }

    [Fact]
    public void ThresholdDescriptionCarriesThresholdValue()
    {
        var hot = Reading("MB_Air_Inlet(2.0.50)", 0x32, criticalHigh: 50);
        Assert.Equal("верхний критический порог (50 °C) — снят",
            SelEventDecoder.EventDescription(RealAnalog, hot));

        var asserted = SelRecord.Parse(RecordBytes(0x078B, 1796621570, 0x01, 0x32, 0x01, 0x59), 0);
        Assert.Equal("верхний критический порог (50 °C) — сработал",
            SelEventDecoder.EventDescription(asserted, hot));

        var low = SelRecord.Parse(RecordBytes(0x078A, 1796621560, 0x01, 0x32, 0x01, 0x02), 0);
        var cold = Reading("DIMM_MOSFET_1(2.0.33)", 0x32, criticalLow: 10);
        Assert.Equal("нижний критический порог (10 °C) — сработал",
            SelEventDecoder.EventDescription(low, cold));

        // Порога нет в снимке — текст без значения.
        Assert.Equal("верхний критический порог — снят",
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
        // 0x20 — адрес BMC (сверен с Get Device ID); прочие генераторы —
        // шестнадцатеричным видом, как в отчёте AIDA64 («0041»).
        Assert.Equal("BMC", SelEventDecoder.SourceName(0x20));
        Assert.Equal("0041", SelEventDecoder.SourceName(0x41));
    }

    [Fact]
    public void OsBootEventsDecode()
    {
        Assert.Equal("OS Boot", SelEventDecoder.SensorTypeName(0x1F));
        Assert.Equal("OS Critical Stop", SelEventDecoder.SensorTypeName(0x20));

        var boot = SelRecord.Parse(RecordBytes(0x018E, 1796313922, 0x1F, 0x01, 0x6F, 0x01), 0);
        Assert.Equal("загрузка завершена (C:)", SelEventDecoder.EventDescription(boot));
    }

    [Fact]
    public void NonSystemRecordFallsBackToRaw()
    {
        // Записи OEM-типов (не 0x02) имеют OEM-разметку: стандартный разбор неприменим.
        var bytes = RecordBytes(0x0190, 1796314223, 0x12, 0x02, 0x6F, 0x03);
        bytes[2] = 0xC0;
        var oem = SelRecord.Parse(bytes, 0);

        Assert.StartsWith("OEM-запись", SelEventDecoder.SensorName(oem));
        Assert.Equal("событие 03 FF FF", SelEventDecoder.EventDescription(oem));
    }

    [Fact]
    public void DeassertionBitChangesButtonWording()
    {
        var released = SelRecord.Parse(RecordBytes(0x0009, 946684834, 0x14, 0xD4, 0xEF, 0x00), 0);
        Assert.True(released.IsDeassertion);
        Assert.Equal("кнопка питания отпущена", SelEventDecoder.EventDescription(released));
    }

    [Fact]
    public void UnknownSensorFallsBackToRawEventData()
    {
        var unknown = SelRecord.Parse(RecordBytes(0x000A, 1783495104, 0x22, 0xD3, 0x6F, 0x77), 0);
        Assert.Equal("событие 77 FF FF", SelEventDecoder.EventDescription(unknown));
    }

    [Fact]
    public void TimestampsAreFormattedAsUtcWallClockWithoutShift()
    {
        // Часы BMC хранят локальное настенное время как эпоху UTC: форматируем как UTC
        // без арифметической поправки — прибавление смещения сдвинуло бы метки на 5 часов.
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
        Assert.Equal("тип 0xFF", SelEventDecoder.SensorTypeName(0xFF));
    }

    [Fact]
    public void GetSelInfoParsesLivePayload()
    {
        // Точный ответ Get SEL Info с живой платы (замер 2026-12-07).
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
        // Запись №1, следующая — №2; запись №2, следующая — конец журнала.
        transport.EnqueueRecord(0x0001, 0x0002, 1783495088, 0x10, 0xD1, 0x6F, 0x02);
        transport.EnqueueRecord(0x0002, IpmiSelReader.LastRecordId, 1783495104, 0x22, 0xD3, 0x6F, 0x05);

        var reader = new IpmiSelReader(transport);
        var result = reader.ReadRecords(IpmiSelReader.FirstRecordId, 100);

        Assert.True(result.IsSuccess);
        Assert.True(result.AtEnd);
        Assert.Equal(2, result.Records.Count);
        Assert.Equal((ushort)1, result.Records[0].RecordId);
        Assert.Equal((ushort)2, result.Records[1].RecordId);

        // Проверенная разметка запроса: бронь(2)=0000 + ID записи(2) + смещение(1)=0 + количество(1)=FF.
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
        Assert.Equal((ushort)3, result.NextRecordId); // продолжение — с третьей записи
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

    /// <summary>Транспорт-заглушка: заранее положенные ответы и журнал запросов.</summary>
    private sealed class FakeTransport : IIpmiTransport
    {
        private readonly Queue<IpmiResponse> _responses = new();

        public List<byte[]> Requests { get; } = [];

        public void Enqueue(IpmiResponse response) => _responses.Enqueue(response);

        /// <summary>
        /// Кладёт ответ Get SEL Entry: ID следующей записи (2 байта) + 16 байт записи.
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