namespace FanControl.Ipmi;

/// <summary>
/// Reads the BMC system event log (SEL) with standard storage commands (NetFn 0x0A).
/// <para>
/// Verified on the live board (BMC 6.02, probes v1–v4): <c>Get SEL Entry</c> accepts exactly
/// a six-byte request — reservation(2)=0000h + record ID(2) + offset(1) + byte count(1);
/// requests of length 5/7/8/9 bytes are rejected with code 0xC7. Byte count = 0 returns an
/// empty record (only the next ID comes); 0xFF — the whole 16-byte record. Reservation is not
/// required for offset 0 and is required for a nonzero offset (without it 0xC5). Record ID
/// 0000h is the first log record, FFFFh — the last.
/// </para>
/// <para>
/// Verified record layout (bytes, 1-indexed): 1–2 record ID, 3 record type (0x02 — system),
/// 4–7 timestamp (32-bit seconds; the BMC clock stores the host's local wall-clock time as a
/// UTC epoch), 8 generator ID, 9 reserved (0x00 on this firmware), 10 event message format
/// version (0x04 — IPMI v2.0), 11 sensor type, 12 sensor number, 13 event direction/type,
/// 14–16 event data 1–3. The "type/number/data" boundaries were cross-checked against the
/// board's SDR dump and the event data column of the AIDA64 report: the constant 0x04 at
/// byte 10 is the format version, not the sensor type.
/// </para>
/// </summary>
public sealed class IpmiSelReader(IIpmiTransport transport)
{
    public const byte StorageNetFunction = 0x0A;
    public const byte GetSelInfoCommand = 0x40;
    public const byte GetSelTimeCommand = 0x48;
    public const byte GetSelEntryCommand = 0x43;

    /// <summary>Request ID for "first log record".</summary>
    public const ushort FirstRecordId = 0x0000;

    /// <summary>Next-record ID meaning "the log is exhausted".</summary>
    public const ushort LastRecordId = 0xFFFF;

    public const int RecordSize = 16;

    private const byte WholeRecord = 0xFF;

    /// <summary>Get SEL Info (0x0A/0x40): version, record count, free space, add/clear time.</summary>
    public IpmiResponse GetSelInfo() => transport.Send(StorageNetFunction, GetSelInfoCommand);

    /// <summary>Get SEL Time (0x0A/0x48): BMC clock as 32-bit seconds (local wall-clock time as UTC epoch).</summary>
    public IpmiResponse GetSelTime() => transport.Send(StorageNetFunction, GetSelTimeCommand);

    /// <summary>
    /// Reads records starting from <paramref name="fromRecordId"/> (FirstRecordId — the first
    /// log record) and walks the log by the next-record ID; stops at the end of the log
    /// (FFFFh) or upon reaching <paramref name="maxCount"/>. A nonzero completion code
    /// is returned as data (project rule: a BMC rejection is data, not an exception).
    /// </summary>
    public IpmiSelReadResult ReadRecords(ushort fromRecordId, int maxCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);

        var records = new List<SelRecord>();
        var current = fromRecordId;

        while (records.Count < maxCount)
        {
            var response = transport.Send(
                StorageNetFunction,
                GetSelEntryCommand,
                [0x00, 0x00, (byte)(current & 0xFF), (byte)(current >> 8), 0x00, WholeRecord]);

            if (!response.IsSuccess)
                return new IpmiSelReadResult(records, current, response.CompletionCode);

            var data = response.Data;
            if (data.Length < 2 + RecordSize)
                return new IpmiSelReadResult(records, current, 0xFF);

            var nextRecordId = (ushort)(data[0] | (data[1] << 8));
            records.Add(SelRecord.Parse(data, 2));

            if (nextRecordId == LastRecordId)
                return new IpmiSelReadResult(records, nextRecordId, 0x00);

            current = nextRecordId;
        }

        return new IpmiSelReadResult(records, current, 0x00);
    }
}

/// <summary>Result of a log walk: records read, the next ID, and the completion code.</summary>
/// <param name="Records">Records read, in walk order.</param>
/// <param name="NextRecordId">ID of the next record (0xFFFF — the log is exhausted).</param>
/// <param name="CompletionCode">Completion code of the last request (0x00 — success).</param>
public sealed record IpmiSelReadResult(
    IReadOnlyList<SelRecord> Records,
    ushort NextRecordId,
    byte CompletionCode)
{
    public bool IsSuccess => CompletionCode == 0x00;

    /// <summary>The log was read to the end.</summary>
    public bool AtEnd => NextRecordId == IpmiSelReader.LastRecordId;
}

/// <summary>
/// One SEL system log record (a 16-byte system event record).
/// Timestamp: epoch seconds in which the BMC stores the host's local wall-clock time
/// as a UTC epoch — display by formatting as UTC, without arithmetic correction.
/// </summary>
public sealed record SelRecord(
    ushort RecordId,
    byte RecordType,
    uint TimestampSeconds,
    byte GeneratorId,
    byte Reserved,
    byte EventMessageRevision,
    byte SensorType,
    byte SensorNumber,
    byte EventDirectionType,
    byte Data1,
    byte Data2,
    byte Data3)
{
    /// <summary>Parses a 16-byte record from a Get SEL Entry response (offset — start of the record data).</summary>
    public static SelRecord Parse(byte[] data, int offset) => new(
        RecordId: (ushort)(data[offset] | (data[offset + 1] << 8)),
        RecordType: data[offset + 2],
        TimestampSeconds: (uint)data[offset + 3]
            | ((uint)data[offset + 4] << 8)
            | ((uint)data[offset + 5] << 16)
            | ((uint)data[offset + 6] << 24),
        GeneratorId: data[offset + 7],
        Reserved: data[offset + 8],
        EventMessageRevision: data[offset + 9],
        SensorType: data[offset + 10],
        SensorNumber: data[offset + 11],
        EventDirectionType: data[offset + 12],
        Data1: data[offset + 13],
        Data2: data[offset + 14],
        Data3: data[offset + 15]);

    /// <summary>Bit 7 of the event direction/type byte: 0 — assertion, 1 — deassertion.</summary>
    public bool IsDeassertion => (EventDirectionType & 0x80) != 0;

    /// <summary>Event data raw, e.g. "02 FF FF" — as in the AIDA64 report.</summary>
    public string RawEventData => $"{Data1:X2} {Data2:X2} {Data3:X2}";
}

/// <summary>Log summary from a Get SEL Info response.</summary>
public sealed record SelInfo(
    byte Version,
    ushort EntryCount,
    ushort FreeSpaceBytes,
    uint LastAddTimeSeconds,
    uint LastDeleteTimeSeconds,
    byte OperationSupport)
{
    public static SelInfo? Parse(IpmiResponse response)
    {
        if (!response.IsSuccess || response.Data.Length < 14) return null;

        var d = response.Data;
        return new SelInfo(
            Version: d[0],
            EntryCount: (ushort)(d[1] | (d[2] << 8)),
            FreeSpaceBytes: (ushort)(d[3] | (d[4] << 8)),
            LastAddTimeSeconds: (uint)d[5] | ((uint)d[6] << 8) | ((uint)d[7] << 16) | ((uint)d[8] << 24),
            LastDeleteTimeSeconds: (uint)d[9] | ((uint)d[10] << 8) | ((uint)d[11] << 16) | ((uint)d[12] << 24),
            OperationSupport: d[13]);
    }
}