using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>
/// Стык для будущей системы оповещений о журнале: реализующие сервисы уведомляются о
/// новых прочитанных записях SEL. Вызывается вне блокировки кэша и один раз на запись;
/// набор реализаций пуст до появления системы оповещений.
/// </summary>
public interface ISelJournalWatcher
{
    void OnNewRecords(IReadOnlyList<SelRecord> records);
}

/// <summary>Состояние журнала в памяти службы.</summary>
public enum SelCacheState
{
    /// <summary>Кэш пуст: первичного чтения ещё не было.</summary>
    Empty,

    /// <summary>Журнал читается (первичное чтение или полное перечитывание).</summary>
    Loading,

    /// <summary>Кэш актуален; выполняются только дочитки новых записей.</summary>
    Ready,

    /// <summary>Журнал сброшен извне: в очереди полное перечитывание.</summary>
    Rescanning,
}

/// <summary>Снимок состояния кэша для эндпоинтов.</summary>
/// <param name="State">Состояние журнала.</param>
/// <param name="CachedCount">Число записей в памяти.</param>
/// <param name="JournalCount">Число записей журнала по последнему <c>Get SEL Info</c> (учтённое).</param>
/// <param name="LastRecordId">ID последней записанной записи (граница дочитки).</param>
/// <param name="Info">Последняя сводка журнала.</param>
/// <param name="BmcTimeSeconds">Последнее чтение часов BMC (сырые секунды).</param>
public sealed record SelCacheSnapshot(
    SelCacheState State,
    int CachedCount,
    int JournalCount,
    ushort LastRecordId,
    SelInfo? Info,
    uint? BmcTimeSeconds);

/// <summary>
/// Журнал событий BMC в памяти службы: при запуске читается фоном (свежие записи первыми,
/// затем старняя история порциями), далее раз в опрос проверяется появление новых записей
/// и дочитываются только они. Журнал очищен извне (число записей уменьшилось) — полное
/// перечитывание. Чтение порционное: доля канала KCS под журналом ограничена паузами
/// между порциями, цикл регулирования не голодает.
/// </summary>
public sealed class SelJournalCache : IHostedService
{
    /// <summary>Сколько последних записей читаются первыми (вкладке нужны прежде всего они).</summary>
    public const int TailSize = 300;

    /// <summary>Максимальный размер страницы для эндпоинта (размер журнала с запасом).</summary>
    public const int MaxPageSize = 5000;

    /// <summary>Период опроса новых записей — граница задержки будущих оповещений.</summary>
    public const int DefaultPollIntervalSeconds = 60;

    private const int TailChunkSize = 25;
    private const int BackfillChunkSize = 50;
    private const int IncrementalChunkSize = 200;
    private static readonly TimeSpan ChunkPause = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan FailurePause = TimeSpan.FromSeconds(30);

    private readonly Func<IIpmiTransport?> _transport;
    private readonly ILogger<SelJournalCache> _log;
    private readonly IEnumerable<ISelJournalWatcher> _watchers;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _failurePause;

    private readonly Lock _gate = new();
    private List<SelRecord> _records = [];
    private ushort _lastRecordId;
    private int _journalCount;
    private SelInfo? _info;
    private uint? _bmcTimeSeconds;
    private SelCacheState _state = SelCacheState.Empty;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public SelJournalCache(
        Func<IIpmiTransport?> transport,
        ILogger<SelJournalCache> log,
        IEnumerable<ISelJournalWatcher> watchers,
        TimeSpan? pollInterval = null,
        TimeSpan? failurePause = null)
    {
        _transport = transport;
        _log = log;
        _watchers = watchers;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(DefaultPollIntervalSeconds);
        _failurePause = failurePause ?? FailurePause;
    }

    /// <summary>Период опроса в секундах (для интерфейса).</summary>
    public int PollIntervalSeconds => (int)Math.Round(_pollInterval.TotalSeconds);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => RunAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        return _loop ?? Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (State is SelCacheState.Empty or SelCacheState.Rescanning)
                    await FillAsync(ct);
                else
                {
                    await PollAsync(ct);
                    await Task.Delay(_pollInterval, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Сбой такта не фатален: следующий цикл повторит чтение (правило проекта).
                _log.LogWarning(ex, "Не удалось прочитать журнал SEL; повтор на следующем цикле");
                try { await Task.Delay(_failurePause, ct); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private SelCacheState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>Первичное наполнение: сначала свежие записи (хвост), затем старняя история.</summary>
    private async Task FillAsync(CancellationToken ct)
    {
        var transport = _transport() ?? throw new InvalidOperationException("IPMI-транспорт недоступен");
        var reader = new IpmiSelReader(transport);

        var info = SelInfo.Parse(reader.GetSelInfo())
            ?? throw new InvalidOperationException("Get SEL Info не выполнен");
        var time = reader.GetSelTime();

        lock (_gate)
        {
            _records = [];
            _lastRecordId = 0;
            _journalCount = info.EntryCount;
            _info = info;
            _bmcTimeSeconds = ParseU32(time.Data);
            _state = SelCacheState.Loading;
        }

        if (info.EntryCount == 0)
        {
            lock (_gate) _state = SelCacheState.Ready;
            return;
        }

        // Хвост: последние TailSize записей, порциями.
        ushort tailFrom = info.EntryCount > TailSize
            ? (ushort)(info.EntryCount - TailSize)
            : IpmiSelReader.FirstRecordId;
        await ReadChunkedAsync(reader, tailFrom, (ushort)(info.EntryCount + 1), TailChunkSize, ct);

        // Старняя история: от первой записи журнала до первой записи хвоста.
        ushort tailFirst;
        lock (_gate) tailFirst = _records.Count > 0 ? _records[0].RecordId : (ushort)0;
        if (tailFirst > IpmiSelReader.FirstRecordId)
            await ReadChunkedAsync(reader, IpmiSelReader.FirstRecordId, tailFirst, BackfillChunkSize, ct);

        lock (_gate) _state = SelCacheState.Ready;
    }

    /// <summary>Чтение от <paramref name="from"/> до записи, меньшей <paramref name="stopExclusive"/>.</summary>
    private async Task ReadChunkedAsync(
        IpmiSelReader reader, ushort from, ushort stopExclusive, int chunkSize, CancellationToken ct)
    {
        var current = from;
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var chunk = reader.ReadRecords(current, chunkSize);
            if (!chunk.IsSuccess)
            {
                _log.LogWarning("Чтение журнала SEL остановлено: код 0x{Code:X2}", chunk.CompletionCode);
                return;
            }

            Append(chunk.Records.Where(r => r.RecordId < stopExclusive).ToList());

            if (chunk.AtEnd || chunk.Records.Count == 0 || chunk.Records[^1].RecordId >= stopExclusive)
                return;

            current = chunk.NextRecordId;
            await Task.Delay(ChunkPause, ct);
        }
    }

    /// <summary>Проверка новых записей: один <c>Get SEL Info</c> и, при росте, дочитка.</summary>
    private async Task PollAsync(CancellationToken ct)
    {
        var transport = _transport() ?? throw new InvalidOperationException("IPMI-транспорт недоступен");
        var reader = new IpmiSelReader(transport);

        var info = SelInfo.Parse(reader.GetSelInfo())
            ?? throw new InvalidOperationException("Get SEL Info не выполнен");
        var time = reader.GetSelTime();

        bool needsRescan;
        int expectedNew;
        ushort from;
        lock (_gate)
        {
            _info = info;
            _bmcTimeSeconds = ParseU32(time.Data);

            needsRescan = info.EntryCount < _journalCount;
            expectedNew = info.EntryCount - _journalCount;
            from = _lastRecordId;
        }

        if (needsRescan)
        {
            _log.LogInformation("Журнал SEL изменён извне (записей стало меньше) — полное перечитывание");
            lock (_gate)
            {
                _records = [];
                _lastRecordId = 0;
                _journalCount = info.EntryCount;
                _state = SelCacheState.Rescanning;
            }
            return;
        }

        if (expectedNew <= 0)
            return;

        // Дочитка только записей с ID больше последней записанной; пропуски ID обходятся
        // штатно (обход по ID следующей записи).
        var read = 0;
        var current = (ushort)(from + 1);
        while (read < expectedNew && read < IncrementalChunkSize)
        {
            ct.ThrowIfCancellationRequested();

            var chunk = reader.ReadRecords(current, Math.Min(IncrementalChunkSize, expectedNew - read));
            if (!chunk.IsSuccess)
            {
                _log.LogWarning("Дочитка журнала SEL остановлена: код 0x{Code:X2}", chunk.CompletionCode);
                break;
            }

            Append(chunk.Records);
            read += chunk.Records.Count;

            if (chunk.AtEnd || chunk.Records.Count == 0)
                break;

            current = chunk.NextRecordId;
            if (read < expectedNew)
                await Task.Delay(ChunkPause, ct);
        }

        // Учёт продвигается на прочитанное: остаток (если уперлись в предел порции)
        // дочитается на следующем опросе.
        lock (_gate) _journalCount += read;
    }

    private void Append(IReadOnlyList<SelRecord> records)
    {
        if (records.Count == 0)
            return;

        lock (_gate)
        {
            _records.AddRange(records);
            foreach (var record in records)
            {
                if (record.RecordId > _lastRecordId)
                    _lastRecordId = record.RecordId;
            }
        }

        // Наблюдатели — вне блокировки: будущий получатель оповещений не должен
        // блокировать чтение журнала.
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.OnNewRecords(records);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Наблюдатель журнала SEL завершился с ошибкой");
            }
        }
    }

    /// <summary>Снимок состояния для эндпоинтов.</summary>
    public SelCacheSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new SelCacheSnapshot(_state, _records.Count, _journalCount, _lastRecordId, _info, _bmcTimeSeconds);
        }
    }

    /// <summary>Срез записей с ID не меньше <paramref name="from"/>, по возрастанию ID.</summary>
    public IReadOnlyList<SelRecord> Slice(ushort from, int limit)
    {
        lock (_gate)
        {
            return _records
                .Where(r => r.RecordId >= from)
                .OrderBy(r => r.RecordId)
                .Take(limit)
                .ToList();
        }
    }

    private static uint? ParseU32(byte[] data) => data.Length >= 4
        ? (uint)data[0] | ((uint)data[1] << 8) | ((uint)data[2] << 16) | ((uint)data[3] << 24)
        : null;
}