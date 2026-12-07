using System.Globalization;
using System.Text;
using FanControl.Core;
using Microsoft.Extensions.Hosting;

namespace FanControl.Service;

/// <summary>Метаданные сенсора для ответа /api/history (CSV хранит только id).</summary>
/// <param name="Id">DeviceID сенсора (стабилен между перезагрузками при том же SDR).</param>
/// <param name="Name">Имя из ElementName.</param>
/// <param name="Kind">Тип величины.</param>
/// <param name="Unit">Инженерные единицы.</param>
public sealed record HistorySensorInfo(string Id, string Name, SensorKind Kind, string Unit);

/// <summary>Ряд истории одного сенсора.</summary>
/// <param name="Id">Sensor id.</param>
/// <param name="Points">Пары [timestampMs, value] в хронологическом порядке; пропущенные слоты отсутствуют.</param>
public sealed record HistorySeriesInfo(string Id, IReadOnlyList<double[]> Points);

/// <summary>Результат запроса истории.</summary>
/// <param name="Sensors">Метаданные сенсоров запроса (реестр стора).</param>
/// <param name="Series">Ряды точек.</param>
public sealed record HistoryQueryResult(
    IReadOnlyList<HistorySensorInfo> Sensors,
    IReadOnlyList<HistorySeriesInfo> Series);

/// <summary>
/// История показаний сенсоров: in-memory ring buffer на 24 часа + дневные CSV-файлы
/// в <c>%ProgramData%\FanControl\history</c>.
/// <para>
/// Единственный источник для <c>/api/history</c>: ring покрывает весь retention,
/// поэтому CSV на запросах не читается — IO из request-пути исключено.
/// </para>
/// <para>
/// Точка съёма — <see cref="SensorSampler.Refresh"/>: <see cref="Record"/> вызывается
/// на каждый снимок и выполняет только in-memory-операции под собственной блокировкой;
/// CSV пишется фоновым циклом, никогда под блокировкой сэмплера. <see cref="Record"/>
/// не бросает: сбой истории не должен влиять на регулирование (failsafe 100 %).
/// </para>
/// </summary>
public sealed class SensorHistoryStore : IHostedService
{
    private const string FilePrefix = "sensor-";
    private const string TimestampFormat = "yyyy-MM-ddTHH:mm:sszzz";

    /// <summary>Очередь CSV на случай недоступного диска: 2 часа бакетов, дальше старые отбрасываются.</summary>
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

        // Каталог можно подменить в тестах: иначе единственным местом проверки
        // остаётся реальный %ProgramData% (паттерн SettingsStore).
        Directory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "FanControl");
        HistoryDirectory = Path.Combine(Directory, "history");
        System.IO.Directory.CreateDirectory(HistoryDirectory);
    }

    public string Directory { get; }
    public string HistoryDirectory { get; }

    /// <summary>
    /// Записать снимок в историю. Вызывается из <see cref="SensorSampler"/> под его
    /// блокировкой, поэтому внутри — только in-memory-операции; CSV остаётся фоновому
    /// циклу. Не бросает ни при каком входе.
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

                    // Реестр метаданных: API обязан уметь подписать серию сенсора,
                    // даже если он исчез из текущего снимка.
                    _metadata[reading.Id] = new HistorySensorInfo(reading.Id, reading.Name, reading.Kind, reading.Unit);
                }

                var closed = _aggregator.Add(sampledAt, values);
                if (closed is not null) Accept(closed);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "История: сбой приёма снимка");
        }
    }

    /// <summary>
    /// Выдача истории из ring buffer. <paramref name="sensorIds"/>: null — все
    /// известные сенсоры; иначе — пересечение с реестром (неизвестные id игнорируются,
    /// ответ остаётся 200).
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
    /// Retention: удалить дневные файлы, целиком вышедшие из 24-часового окна
    /// (остаются сегодняшняя и вчерашняя файлы — вчерашний нужен tail-загрузке),
    /// и вытеснить из ring сенсоры, не встречавшиеся сутки. Метаданные сенсоров
    /// сохраняются: серия может понадобиться для уже исчезнувшего из снимков датчика.
    /// Вызывать под блокировкой стора; в тестах — в одиночку.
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
                _logger.LogInformation("История: удалён устаревший файл {File}", file);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "История: не удалось удалить {File}", file);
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

        // Остановочный фляш: открытый бакет закрывается принудительно (иначе
        // теряются данные за последние 10 секунд), очередь CSV сбрасывается.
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
            _logger.LogWarning(ex, "История: сбой остановочного фляша");
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(LoopPeriod);
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
        {
            // Сбой одного тика не убивает цикл: залоченный файл переживается,
            // следующий такт продолжает (правило DOX службы).
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "История: сбой такта фонового цикла");
            }
        }
    }

    private void Tick()
    {
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            // Бакеты, не закрытые из-за отсутствия новых снимков (IPMI недоступен),
            // закрываются здесь — иначе API их не увидит.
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
            _logger.LogWarning("История: очередь CSV переполнена, самые старые бакеты отброшены");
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
            // Очередь сохраняется: повтор на следующем тике.
            _logger.LogWarning(ex, "История: журнал недоступен, бакеты останутся в очереди");
        }
    }

    private void AppendBucket(HistoryBucket bucket)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(bucket.StartMs).ToLocalTime();

        // Дата в имени пересчитывается на каждом бакете — файл не «залипает»
        // на дате старта службы (иначе журнал молча рос бы неделями в одном файле).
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

        // Хронологический порядок: вчерашний файл -> сегодняшний. Ring на 24 часа
        // при загрузке двух дней штатно вытесняет старейшие бакеты; обратный порядок
        // затёр бы сегодняшние данные вчерашними.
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
            _logger.LogWarning(ex, "История: не удалось прочитать {File}", path);
            return;
        }

        foreach (var line in lines)
        {
            // Битые и оборванные строки (краш во время дозаписи) пропускаются,
            // а не роняют загрузку.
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

            // Монотонность: строки, старше последнего принятого таймстемпа сенсора,
            // пропускаются — шаг системных часов назад не перемешает ring.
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
    /// Точки ответа. Шаг 10 с — сырые бакеты; крупнее — unweighted-усреднение
    /// по интервалам, выровненным по epoch. Среднее средних принято осознанно:
    /// смещение на неравновесных бакетах пренебрежимо для вентиляционной
    /// телеметрии, а слот ring остаётся 16 байт.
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