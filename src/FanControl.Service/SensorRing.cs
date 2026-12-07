namespace FanControl.Service;

/// <summary>
/// Кольцевой буфер бакетов одного сенсора: 24 часа по 10 секунд (8640 слотов,
/// 16 байт на слот — без строк на точку). При переполнении вытесняется старейший
/// бакет, поэтому загрузка двух дневных файлов при старте оставляет ровно
/// последние 24 часа.
/// </summary>
public sealed class SensorRing
{
    /// <summary>24 ч / 10 с.</summary>
    public const int Capacity = 24 * 60 * 60 / HistoryAggregator.BucketSeconds;

    private readonly (long TsMs, double Value)[] _slots = new (long, double)[Capacity];
    private int _head; // индекс следующей записи; при заполненном буфере указывает на старейший
    private int _count;

    /// <summary>Таймстемп последнего принятого бакета (0 — буфер пуст).</summary>
    public long LastTsMs => _count == 0 ? 0 : _slots[(_head - 1 + Capacity) % Capacity].TsMs;

    public void Add(long tsMs, double value)
    {
        _slots[_head] = (tsMs, value);
        _head = (_head + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    /// <summary>Точки в хронологическом порядке (старые -> новые) в диапазоне [fromMs, toMs].</summary>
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