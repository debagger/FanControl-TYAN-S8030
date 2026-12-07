namespace FanControl.Ipmi;

/// <summary>
/// Читает системный журнал событий BMC (SEL) стандартными командами хранилища (NetFn 0x0A).
/// <para>
/// Проверено на живой плате (BMC 6.02, зонды v1–v4): <c>Get SEL Entry</c> принимает ровно
/// шестибайтовый запрос — бронь(2)=0000h + ID записи(2) + смещение(1) + количество байт(1);
/// запросы длиной 5/7/8/9 байт отвергаются кодом 0xC7. Количество байт = 0 возвращает пустую
/// запись (приходит только ID следующей); 0xFF — всю 16-байтовую запись. Бронь не требуется
/// для смещения 0 и обязательна для ненулевого смещения (без неё 0xC5). ID записи 0000h —
/// первая запись журнала, FFFFh — последняя.
/// </para>
/// <para>
/// Проверенная разметка записи (байты, 1-индексация): 1–2 ID записи, 3 тип записи (0x02 —
/// системная), 4–7 метка времени (32-битные секунды; часы BMC хранят локальное настенное
/// время хоста как эпоху UTC), 8 идентификатор генератора, 9 зарезервировано (0x00 на этой
/// прошивке), 10 версия формата сообщений событий (0x04 — IPMI v2.0), 11 тип сенсора,
/// 12 номер сенсора, 13 направление/тип события, 14–16 данные события 1–3. Границы
/// «тип/номер/данные» сверены с SDR-дампом платы и колонкой данных события отчёта AIDA64:
/// константа 0x04 на байте 10 — версия формата, а не тип сенсора.
/// </para>
/// </summary>
public sealed class IpmiSelReader(IIpmiTransport transport)
{
    public const byte StorageNetFunction = 0x0A;
    public const byte GetSelInfoCommand = 0x40;
    public const byte GetSelTimeCommand = 0x48;
    public const byte GetSelEntryCommand = 0x43;

    /// <summary>ID запроса «первая запись журнала».</summary>
    public const ushort FirstRecordId = 0x0000;

    /// <summary>ID следующей записи, означающий «журнал закончился».</summary>
    public const ushort LastRecordId = 0xFFFF;

    public const int RecordSize = 16;

    private const byte WholeRecord = 0xFF;

    /// <summary>Get SEL Info (0x0A/0x40): версия, число записей, свободное место, время добавления/очистки.</summary>
    public IpmiResponse GetSelInfo() => transport.Send(StorageNetFunction, GetSelInfoCommand);

    /// <summary>Get SEL Time (0x0A/0x48): часы BMC как 32-битные секунды (локальное настенное время как эпоха UTC).</summary>
    public IpmiResponse GetSelTime() => transport.Send(StorageNetFunction, GetSelTimeCommand);

    /// <summary>
    /// Читает записи, начиная с <paramref name="fromRecordId"/> (FirstRecordId — первая запись
    /// журнала), и обходит журнал по ID следующей записи; останавливается на конце журнала
    /// (FFFFh) или по достижении <paramref name="maxCount"/>. Ненулевой код завершения
    /// возвращается как данные (правило проекта: отказ BMC — это данные, а не исключение).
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

/// <summary>Результат обхода журнала: прочитанные записи, ID следующей и код завершения.</summary>
/// <param name="Records">Прочитанные записи в порядке обхода.</param>
/// <param name="NextRecordId">ID следующей записи (0xFFFF — журнал закончился).</param>
/// <param name="CompletionCode">Код завершения последнего запроса (0x00 — успех).</param>
public sealed record IpmiSelReadResult(
    IReadOnlyList<SelRecord> Records,
    ushort NextRecordId,
    byte CompletionCode)
{
    public bool IsSuccess => CompletionCode == 0x00;

    /// <summary>Журнал прочитан до конца.</summary>
    public bool AtEnd => NextRecordId == IpmiSelReader.LastRecordId;
}

/// <summary>
/// Одна запись системного журнала SEL (16-байтовая запись системного события).
/// Метка времени: секунды эпохи, в которых BMC хранит локальное настенное время хоста
/// как эпоху UTC — отображать форматированием как UTC, без арифметической поправки.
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
    /// <summary>Разбор 16-байтовой записи из ответа Get SEL Entry (смещение — начало данных записи).</summary>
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

    /// <summary>Бит 7 байта направления/типа события: 0 — установление (assertion), 1 — снятие (deassertion).</summary>
    public bool IsDeassertion => (EventDirectionType & 0x80) != 0;

    /// <summary>Данные события исходно, например «02 FF FF» — как в отчёте AIDA64.</summary>
    public string RawEventData => $"{Data1:X2} {Data2:X2} {Data3:X2}";
}

/// <summary>Сводка журнала из ответа Get SEL Info.</summary>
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