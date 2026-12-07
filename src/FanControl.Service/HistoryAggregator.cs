namespace FanControl.Service;

/// <summary>
/// Закрытый бакет истории: начало интервала и среднее значение каждого сенсора,
/// попавшего в бакет.
/// </summary>
/// <param name="StartMs">Начало бакета, выровненное по границе 10 с (мс эпохи, UTC).</param>
/// <param name="Values">Среднее по сенсору (id -> значение); сенсоры, отсутствовавшие в снимках, отсутствуют и здесь.</param>
public sealed record HistoryBucket(long StartMs, IReadOnlyDictionary<string, double> Values);

/// <summary>
/// Раскладка показаний по 10-секундным бакетам, выровненным по wall-clock
/// (границы бакета — кратные 10 с моменты, а не «каждый N-й вызов»: при настраиваемом
/// периоде такта 1–60 с счётчик вызовов давал бы дырявые или склеенные бакеты).
/// <para>
/// Чистая логика без IO: время приходит снаружи. Снимок с одним таймстемпом целиком
/// попадает в один бакет: пер-сенсорные метки времени перечисления CIM-провайдера
/// (оно занимает секунды) размазали бы снимок по соседним бакетам.
/// </para>
/// </summary>
public sealed class HistoryAggregator
{
    public const int BucketSeconds = 10;
    private const long BucketMs = BucketSeconds * 1000L;

    private long _openStartMs;
    private Dictionary<string, (double Sum, int Count)> _open = new();

    /// <summary>Граница бакета, в который попадает момент (floor по 10 с).</summary>
    public static long FloorToBucket(DateTimeOffset at) => at.ToUnixTimeMilliseconds() / BucketMs * BucketMs;

    /// <summary>
    /// Добавить снимок. Возвращает бакет, закрытый наступлением новой границы, если
    /// открытый бакет сменился. Снимок с моментом раньше открытого бакета (шаг
    /// системных часов назад) игнорируется — порядок в истории не нарушается.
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
    /// Закрыть открытый бакет, если его граница уже прошла, — даже если новых
    /// снимков не было (IPMI недоступен). Иначе последний бакет невидим для API.
    /// </summary>
    public HistoryBucket? FlushClosed(DateTimeOffset now)
    {
        if (_openStartMs == 0 || FloorToBucket(now) <= _openStartMs) return null;
        return CloseOpen();
    }

    /// <summary>Принудительно закрыть открытый бакет (остановка службы): потери нулевые.</summary>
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