using System.Globalization;
using System.Text;
using FanControl.Core;
using Microsoft.Extensions.Hosting;

namespace FanControl.Service;

/// <summary>Sensor metadata for the /api/history response (CSV stores only id).</summary>
/// <param name="Id">Sensor DeviceID (stable across reboots with the same SDR).</param>
/// <param name="Name">Name from ElementName.</param>
/// <param name="Kind">Quantity type.</param>
/// <param name="Unit">Engineering units.</param>
public sealed record HistorySensorInfo(string Id, string Name, SensorKind Kind, string Unit);

/// <summary>History series of one sensor.</summary>
/// <param name="Id">Sensor id.</param>
/// <param name="Points">[timestampMs, value] pairs in chronological order; missed slots are absent.</param>
public sealed record HistorySeriesInfo(string Id, IReadOnlyList<double[]> Points);

/// <summary>History query result.</summary>
/// <param name="Sensors">Metadata of the queried sensors (store registry).</param>
/// <param name="Series">Point series.</param>
public sealed record HistoryQueryResult(
    IReadOnlyList<HistorySensorInfo> Sensors,
    IReadOnlyList<HistorySeriesInfo> Series);

/// <summary>
/// Sensor reading history: in-memory ring buffer for 24 hours + daily CSV files
/// in <c>%ProgramData%\FanControl\history</c>.
/// <para>
/// The single source for <c>/api/history</c>: the ring covers the whole retention,
/// so CSV is not read on requests — IO is excluded from the request path.
/// </para>
/// <para>
/// Sampling point — <see cref="SensorSampler.Refresh"/>: <see cref="Record"/> is called
/// on every snapshot and performs only in-memory operations under its own lock;
/// CSV is written by the background loop, never under the sampler's lock. <see cref="Record"/>
/// does not throw: a history failure must not affect regulation (failsafe 100 %).
/// </para>
/// </summary>
public sealed class SensorHistoryStore : IHostedService
{
    private const string FilePrefix = "sensor-";
    private const string TimestampFormat = "yyyy-MM-ddTHH:mm:sszzz";

    /// <summary>CSV queue for an unavailable disk: 2 hours of buckets, older ones are dropped.</summary>
    private const int PendingCsvLimit = 720;

    private static readonly TimeSpan LoopPeriod = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SweepPeriod = TimeSpan.FromHours(1);

    private readonly ILogger<SensorHistoryStore> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();

    private readonly HistoryAggregator _aggregator = new();
    private readonly Dictionary<string, SensorRing> _rings = new();
    private readonly Dictionary<string, HistorySensorInfo> _metadata = new();
    private readonly List<HistoryBucket> _pendingCsv = new();

    private DateTimeOffset _lastSweep = DateTimeOffset.MinValue;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public SensorHistoryStore(ILogger<SensorHistoryStore> logger, TimeProvider timeProvider, string? baseDirectory = null)
    {
        _logger = logger;
        _timeProvider = timeProvider;

        // The directory can be substituted in tests: otherwise the only place to verify
        // remains the real %ProgramData% (SettingsStore pattern).
        Directory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "FanControl");
        HistoryDirectory = Path.Combine(Directory, "history");
        System.IO.Directory.CreateDirectory(HistoryDirectory);
    }

    public string Directory { get; }
    public string HistoryDirectory { get; }

    /// <summary>
    /// Record a snapshot into history. Called from <see cref="SensorSampler"/> under its
    /// lock, so inside — only in-memory operations; CSV remains for the background
    /// loop. Never throws on any input.
    /// </summary>
    public void Record(DateTimeOffset sampledAt, IReadOnlyList<SensorReading> readings)
    {
        if (readings.Count == 0) return;

        try
        {
            lock (_gate)
            {
                var values = new Dictionary<string, double>(readings.Count);
                foreach (var reading in readings)
                {
                    values[reading.Id] = reading.Value;

                    // Metadata registry: the API must be able to label a sensor's series
                    // even if it disappeared from the current snapshot.
                    _metadata[reading.Id] = new HistorySensorInfo(reading.Id, reading.Name, reading.Kind, reading.Unit);
                }

                var closed = _aggregator.Add(sampledAt, values);
                if (closed is not null) Accept(closed);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "History: snapshot accept failure");
        }
    }

    /// <summary>
    /// Serving history from the ring buffer. <paramref name="sensorIds"/>: null — all
    /// known sensors; otherwise — intersection with the registry (unknown ids are ignored,
    /// the response stays 200).
    /// </summary>
    public HistoryQueryResult Query(DateTimeOffset from, DateTimeOffset to, int intervalSeconds, IReadOnlyList<string>? sensorIds)
    {
        lock (_gate)
        {
            var fromMs = from.ToUnixTimeMilliseconds();
            var toMs = to.ToUnixTimeMilliseconds();
            var stepMs = (long)Math.Max(1, intervalSeconds) * 1000;

            var ids = (sensorIds is null
                    ? _metadata.Keys
                    : sensorIds.Where(_metadata.ContainsKey))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            ids.Sort(StringComparer.Ordinal);

            var sensors = ids.Select(id => _metadata[id]).ToList();

            var series = new List<HistorySeriesInfo>(ids.Count);
            foreach (var id in ids)
            {
                var points = _rings.TryGetValue(id, out var ring)
                    ? Aggregate(ring.Range(fromMs, toMs), stepMs)
                    : (IReadOnlyList<double[]>)[];
                series.Add(new HistorySeriesInfo(id, points));
            }

            return new HistoryQueryResult(sensors, series);
        }
    }

    /// <summary>
    /// Retention: delete daily files that fell entirely out of the 24-hour window
    /// (today's and yesterday's files remain — yesterday's is needed for tail loading),
    /// and evict from the ring sensors not seen for a day. Sensor metadata
    /// is kept: a series may be needed for a sensor already gone from snapshots.
    /// Call under the store lock; in tests — on its own.
    /// </summary>
    public void SweepRetention(DateTimeOffset now)
    {
        var cutoff = now.AddDays(-1);
        var cutoffDate = cutoff.Date;
        var cutoffMs = cutoff.ToUnixTimeMilliseconds();

        foreach (var file in System.IO.Directory.GetFiles(HistoryDirectory, $"{FilePrefix}*.csv"))
        {
            if (!TryGetFileDate(file, out var date) || date >= cutoffDate) continue;

            try
            {
                File.Delete(file);
                _logger.LogInformation("History: stale file deleted {File}", file);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "History: failed to delete {File}", file);
            }
        }

        foreach (var id in _rings.Keys.ToList())
        {
            if (_rings[id].LastTsMs < cutoffMs) _rings.Remove(id);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        LoadTail();

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => RunLoopAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_cts is not null) _cts.Cancel();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }

        // Stop flush: the open bucket is force-closed (otherwise the last 10 seconds
        // of data are lost), the CSV queue is flushed.
        try
        {
            lock (_gate)
            {
                var open = _aggregator.CloseOpen();
                if (open is not null) Accept(open);
                FlushPendingCsv();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "History: stop flush failure");
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(LoopPeriod);
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
        {
            // A single tick failure does not kill the loop: a locked file is survived,
            // the next tick continues (service DOX rule).
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "History: background loop tick failure");
            }
        }
    }

    private void Tick()
    {
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            // Buckets not closed because there were no new snapshots (IPMI unavailable)
            // are closed here — otherwise the API would not see them.
            HistoryBucket? bucket;
            while ((bucket = _aggregator.FlushClosed(now)) is not null)
                Accept(bucket);

            FlushPendingCsv();

            if (now - _lastSweep >= SweepPeriod)
            {
                SweepRetention(now);
                _lastSweep = now;
            }
        }
    }

    private void Accept(HistoryBucket bucket)
    {
        foreach (var (id, value) in bucket.Values)
        {
            if (!_rings.TryGetValue(id, out var ring))
            {
                ring = new SensorRing();
                _rings[id] = ring;
            }
            ring.Add(bucket.StartMs, value);
        }

        _pendingCsv.Add(bucket);
        if (_pendingCsv.Count > PendingCsvLimit)
        {
            _pendingCsv.RemoveRange(0, _pendingCsv.Count - PendingCsvLimit);
            _logger.LogWarning("History: CSV queue overflowed, oldest buckets dropped");
        }
    }

    private void FlushPendingCsv()
    {
        if (_pendingCsv.Count == 0) return;

        try
        {
            foreach (var bucket in _pendingCsv)
                AppendBucket(bucket);
            _pendingCsv.Clear();
        }
        catch (IOException ex)
        {
            // The queue is kept: retry on the next tick.
            _logger.LogWarning(ex, "History: log unavailable, buckets stay in the queue");
        }
    }

    private void AppendBucket(HistoryBucket bucket)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(bucket.StartMs).ToLocalTime();

        // The date in the name is recomputed on every bucket — the file does not "stick"
        // to the service start date (otherwise the log would silently grow for weeks in one file).
        var path = Path.Combine(HistoryDirectory, $"{FilePrefix}{at:yyyyMMdd}.csv");

        var isNew = !File.Exists(path);
        var builder = new StringBuilder();
        if (isNew)
            builder.AppendLine("timestamp;sensorId;value");

        var stamp = at.ToString(TimestampFormat, CultureInfo.InvariantCulture);
        foreach (var (id, value) in bucket.Values)
        {
            builder.Append(stamp).Append(';').Append(id).Append(';')
                   .Append(value.ToString(CultureInfo.InvariantCulture)).AppendLine();
        }

        File.AppendAllText(path, builder.ToString());
    }

    private void LoadTail()
    {
        var now = _timeProvider.GetUtcNow();
        var cutoffDate = now.AddDays(-1).Date;

        // Chronological order: yesterday's file -> today's. The 24-hour ring
        // normally evicts the oldest buckets when two days are loaded; the reverse order
        // would overwrite today's data with yesterday's.
        var files = System.IO.Directory.GetFiles(HistoryDirectory, $"{FilePrefix}*.csv")
            .Where(file => TryGetFileDate(file, out var date) && date >= cutoffDate)
            .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal)
            .ToList();

        foreach (var file in files)
            LoadFile(file);
    }

    private void LoadFile(string path)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "History: failed to read {File}", path);
            return;
        }

        foreach (var line in lines)
        {
            // Broken and truncated lines (crash during append) are skipped,
            // they do not break loading.
            var parts = line.Split(';');
            if (parts.Length != 3 || parts[0] == "timestamp") continue;

            if (!HistoryQueryResolver.TryParseTimestamp(parts[0], out var at))
                continue;

            if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                continue;

            var id = parts[1];
            if (!_rings.TryGetValue(id, out var ring))
            {
                ring = new SensorRing();
                _rings[id] = ring;
            }

            var tsMs = at.ToUnixTimeMilliseconds();

            // Monotonicity: lines older than the sensor's last accepted timestamp
            // are skipped — a system clock step back will not scramble the ring.
            if (ring.LastTsMs != 0 && tsMs <= ring.LastTsMs) continue;

            ring.Add(tsMs, value);
        }
    }

    private static bool TryGetFileDate(string path, out DateTime date)
    {
        date = default;
        var name = Path.GetFileNameWithoutExtension(path);
        if (!name.StartsWith(FilePrefix, StringComparison.Ordinal)) return false;

        var digits = name[FilePrefix.Length..];
        if (digits.Length != 8) return false;
        foreach (var ch in digits)
        {
            if (!char.IsDigit(ch)) return false;
        }

        var yyyymmdd = int.Parse(digits, CultureInfo.InvariantCulture);
        var year = yyyymmdd / 10000;
        var month = yyyymmdd / 100 % 100;
        var day = yyyymmdd % 100;
        return DateTime.TryParseExact(
            $"{year:0000}-{month:00}-{day:00}", "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>
    /// Response points. Step 10 s — raw buckets; larger — unweighted averaging
    /// over intervals aligned to the epoch. Mean of means is a deliberate choice:
    /// the bias on unbalanced buckets is negligible for fan
    /// telemetry, and the ring slot stays 16 bytes.
    /// </summary>
    private static IReadOnlyList<double[]> Aggregate(IReadOnlyList<(long TsMs, double Value)> points, long stepMs)
    {
        if (stepMs <= HistoryAggregator.BucketSeconds * 1000L)
            return points.Select(p => new double[] { p.TsMs, p.Value }).ToList();

        var result = new List<double[]>();
        long? groupStart = null;
        var sum = 0d;
        var count = 0;

        foreach (var (tsMs, value) in points)
        {
            var start = tsMs / stepMs * stepMs;
            if (groupStart is not null && start != groupStart)
            {
                result.Add(new double[] { groupStart.Value, sum / count });
                sum = 0;
                count = 0;
            }

            groupStart = start;
            sum += value;
            count++;
        }

        if (groupStart is not null)
            result.Add(new double[] { groupStart.Value, sum / count });

        return result;
    }
}