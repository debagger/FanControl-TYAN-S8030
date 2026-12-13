namespace FanControl.Service;

/// <summary>
/// A closed history bucket: interval start and the average value of every sensor
/// that fell into the bucket.
/// </summary>
/// <param name="StartMs">Bucket start, aligned to a 10 s boundary (epoch ms, UTC).</param>
/// <param name="Values">Average per sensor (id -> value); sensors absent from the snapshots are absent here too.</param>
public sealed record HistoryBucket(long StartMs, IReadOnlyDictionary<string, double> Values);

/// <summary>
/// Layout of readings into 10-second buckets aligned to wall-clock
/// (bucket boundaries are multiples of 10 s, not "every Nth call": with a configurable
/// tick period of 1–60 s a call counter would give holed or merged buckets).
/// <para>
/// Pure logic without IO: time comes from outside. A snapshot with a single timestamp
/// falls entirely into one bucket: per-sensor timestamps of the CIM provider enumeration
/// (which takes seconds) would smear the snapshot across neighboring buckets.
/// </para>
/// </summary>
public sealed class HistoryAggregator
{
    public const int BucketSeconds = 10;
    private const long BucketMs = BucketSeconds * 1000L;

    private long _openStartMs;
    private Dictionary<string, (double Sum, int Count)> _open = new();

    /// <summary>Bucket boundary the moment falls into (floor to 10 s).</summary>
    public static long FloorToBucket(DateTimeOffset at) => at.ToUnixTimeMilliseconds() / BucketMs * BucketMs;

    /// <summary>
    /// Add a snapshot. Returns the bucket closed by the arrival of a new boundary, if
    /// the open bucket changed. A snapshot with a moment earlier than the open bucket (a
    /// system clock step back) is ignored — the order in history is not broken.
    /// </summary>
    public HistoryBucket? Add(DateTimeOffset sampledAt, IReadOnlyDictionary<string, double> values)
    {
        var start = FloorToBucket(sampledAt);
        HistoryBucket? closed = null;

        if (_openStartMs != 0)
        {
            if (start > _openStartMs) closed = CloseOpen();
            else if (start < _openStartMs) return null;
        }

        if (_openStartMs == 0) _openStartMs = start;

        foreach (var (id, value) in values)
        {
            var slot = _open.TryGetValue(id, out var existing) ? existing : (Sum: 0d, Count: 0);
            _open[id] = (slot.Sum + value, slot.Count + 1);
        }

        return closed;
    }

    /// <summary>
    /// Close the open bucket if its boundary has already passed, even if there were no
    /// new snapshots (IPMI unavailable). Otherwise the last bucket is invisible to the API.
    /// </summary>
    public HistoryBucket? FlushClosed(DateTimeOffset now)
    {
        if (_openStartMs == 0 || FloorToBucket(now) <= _openStartMs) return null;
        return CloseOpen();
    }

    /// <summary>Force-close the open bucket (service stop): losses are zero.</summary>
    public HistoryBucket? CloseOpen()
    {
        if (_openStartMs == 0) return null;

        var values = new Dictionary<string, double>(_open.Count);
        foreach (var (id, slot) in _open)
            values[id] = slot.Sum / slot.Count;

        var bucket = new HistoryBucket(_openStartMs, values);
        _openStartMs = 0;
        _open = new Dictionary<string, (double Sum, int Count)>();
        return bucket;
    }

    public bool HasOpenBucket => _openStartMs != 0;
}