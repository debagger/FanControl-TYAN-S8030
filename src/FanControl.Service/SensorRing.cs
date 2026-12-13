namespace FanControl.Service;

/// <summary>
/// Ring buffer of one sensor's buckets: 24 hours at 10 seconds (8640 slots,
/// 16 bytes per slot — no strings per point). On overflow the oldest
/// bucket is evicted, so loading two daily files at startup leaves exactly
/// the last 24 hours.
/// </summary>
public sealed class SensorRing
{
    /// <summary>24 h / 10 s.</summary>
    public const int Capacity = 24 * 60 * 60 / HistoryAggregator.BucketSeconds;

    private readonly (long TsMs, double Value)[] _slots = new (long, double)[Capacity];
    private int _head; // index of the next write; when the buffer is full it points at the oldest
    private int _count;

    /// <summary>Timestamp of the last accepted bucket (0 — buffer empty).</summary>
    public long LastTsMs => _count == 0 ? 0 : _slots[(_head - 1 + Capacity) % Capacity].TsMs;

    public void Add(long tsMs, double value)
    {
        _slots[_head] = (tsMs, value);
        _head = (_head + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    /// <summary>Points in chronological order (old -> new) within [fromMs, toMs].</summary>
    public List<(long TsMs, double Value)> Range(long fromMs, long toMs)
    {
        var result = new List<(long, double)>();
        for (var i = 0; i < _count; i++)
        {
            var index = _count < Capacity ? i : (_head + i) % Capacity;
            var (tsMs, value) = _slots[index];
            if (tsMs >= fromMs && tsMs <= toMs) result.Add((tsMs, value));
        }
        return result;
    }
}