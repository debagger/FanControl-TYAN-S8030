using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>
/// Seam for a future journal notification system: implementing services are notified about
/// newly read SEL records. Called outside the cache lock and once per batch;
/// the set of implementations is empty until a notification system appears.
/// </summary>
public interface ISelJournalWatcher
{
    void OnNewRecords(IReadOnlyList<SelRecord> records);
}

/// <summary>Journal state in the service memory.</summary>
public enum SelCacheState
{
    /// <summary>Cache empty: the primary read has not happened yet.</summary>
    Empty,

    /// <summary>Journal is being read (primary read or full re-read).</summary>
    Loading,

    /// <summary>Cache is up to date; only incremental reads of new records run.</summary>
    Ready,

    /// <summary>Journal was reset externally: a full re-read is queued.</summary>
    Rescanning,
}

/// <summary>Cache state snapshot for the endpoints.</summary>
/// <param name="State">Journal state.</param>
/// <param name="CachedCount">Number of records in memory.</param>
/// <param name="JournalCount">Journal record count per the last <c>Get SEL Info</c> (accounted).</param>
/// <param name="LastRecordId">ID of the last recorded entry (incremental-read boundary).</param>
/// <param name="Info">Last journal summary.</param>
/// <param name="BmcTimeSeconds">Last BMC clock reading (raw seconds).</param>
public sealed record SelCacheSnapshot(
    SelCacheState State,
    int CachedCount,
    int JournalCount,
    ushort LastRecordId,
    SelInfo? Info,
    uint? BmcTimeSeconds);

/// <summary>
/// BMC event journal in the service memory: read in the background at startup (fresh records
/// first, then older history in chunks), then every poll checks for new records
/// and reads only them. Journal cleared externally (record count decreased) — a full
/// re-read. Reading is chunked: the KCS channel share taken by the journal is bounded by pauses
/// between chunks, the regulation loop does not starve.
/// </summary>
public sealed class SelJournalCache : IHostedService
{
    /// <summary>How many recent records are read first (the tab needs them above all).</summary>
    public const int TailSize = 300;

    /// <summary>Maximum page size for the endpoint (journal size with headroom).</summary>
    public const int MaxPageSize = 5000;

    /// <summary>Poll period for new records — the upper bound of future notification delay.</summary>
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

    /// <summary>Poll period in seconds (for the interface).</summary>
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
                // A failed tick is not fatal: the next cycle retries the read (project rule).
                _log.LogWarning(ex, "Failed to read SEL journal; retry on the next cycle");
                try { await Task.Delay(_failurePause, ct); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private SelCacheState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>Primary fill: fresh records first (tail), then older history.</summary>
    private async Task FillAsync(CancellationToken ct)
    {
        var transport = _transport() ?? throw new InvalidOperationException("IPMI transport unavailable");
        var reader = new IpmiSelReader(transport);

        var info = SelInfo.Parse(reader.GetSelInfo())
            ?? throw new InvalidOperationException("Get SEL Info failed");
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

        // Tail: the last TailSize records, in chunks.
        ushort tailFrom = info.EntryCount > TailSize
            ? (ushort)(info.EntryCount - TailSize)
            : IpmiSelReader.FirstRecordId;
        await ReadChunkedAsync(reader, tailFrom, (ushort)(info.EntryCount + 1), TailChunkSize, ct);

        // Older history: from the first journal record to the first tail record.
        ushort tailFirst;
        lock (_gate) tailFirst = _records.Count > 0 ? _records[0].RecordId : (ushort)0;
        if (tailFirst > IpmiSelReader.FirstRecordId)
            await ReadChunkedAsync(reader, IpmiSelReader.FirstRecordId, tailFirst, BackfillChunkSize, ct);

        lock (_gate) _state = SelCacheState.Ready;
    }

    /// <summary>Read from <paramref name="from"/> up to the record before <paramref name="stopExclusive"/>.</summary>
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
                _log.LogWarning("SEL journal read stopped: code 0x{Code:X2}", chunk.CompletionCode);
                return;
            }

            Append(chunk.Records.Where(r => r.RecordId < stopExclusive).ToList());

            if (chunk.AtEnd || chunk.Records.Count == 0 || chunk.Records[^1].RecordId >= stopExclusive)
                return;

            current = chunk.NextRecordId;
            await Task.Delay(ChunkPause, ct);
        }
    }

    /// <summary>Check for new records: one <c>Get SEL Info</c> and, on growth, an incremental read.</summary>
    private async Task PollAsync(CancellationToken ct)
    {
        var transport = _transport() ?? throw new InvalidOperationException("IPMI transport unavailable");
        var reader = new IpmiSelReader(transport);

        var info = SelInfo.Parse(reader.GetSelInfo())
            ?? throw new InvalidOperationException("Get SEL Info failed");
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
            _log.LogInformation("SEL journal changed externally (record count decreased) — full re-read");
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

        // Incremental read of records with ID greater than the last recorded one; ID gaps are
        // handled normally (walk by next-record ID).
        var read = 0;
        var current = (ushort)(from + 1);
        while (read < expectedNew && read < IncrementalChunkSize)
        {
            ct.ThrowIfCancellationRequested();

            var chunk = reader.ReadRecords(current, Math.Min(IncrementalChunkSize, expectedNew - read));
            if (!chunk.IsSuccess)
            {
                _log.LogWarning("SEL journal incremental read stopped: code 0x{Code:X2}", chunk.CompletionCode);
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

        // Accounting advances by what was read: the remainder (if the chunk limit was hit)
        // is read on the next poll.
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

        // Watchers — outside the lock: the future notification receiver must not
        // block journal reading.
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.OnNewRecords(records);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "SEL journal watcher failed with an error");
            }
        }
    }

    /// <summary>State snapshot for the endpoints.</summary>
    public SelCacheSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new SelCacheSnapshot(_state, _records.Count, _journalCount, _lastRecordId, _info, _bmcTimeSeconds);
        }
    }

    /// <summary>Slice of records with ID not less than <paramref name="from"/>, ascending by ID.</summary>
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