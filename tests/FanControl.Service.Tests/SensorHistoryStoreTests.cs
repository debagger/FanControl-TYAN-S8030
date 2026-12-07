using FanControl.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace FanControl.Service.Tests;

/// <summary>
/// Хранилище истории: ring buffer, реестр метаданных, CSV, tail-загрузка, retention.
/// Временной каталог и подменные часы — как в SettingsStoreTests: реальный
/// %ProgramData% не трогаем, сон и ожидание не используем.
/// </summary>
public sealed class SensorHistoryStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(5));

    private readonly string _directory;
    private readonly FakeTimeProvider _time = new();

    public SensorHistoryStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "fancontrol-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_directory);
    }

    private SensorHistoryStore CreateStore() => new(NullLogger<SensorHistoryStore>.Instance, _time, _directory);

    private static SensorReading Reading(string id, double value) =>
        new() { Id = id, Name = $"Sensor_{id}", Kind = SensorKind.Temperature, Value = value, Unit = "°C" };

    [Fact]
    public void RecordFeedsQueryAfterBucketCloses()
    {
        var store = CreateStore();

        store.Record(T0, [Reading("96.0.32", 45)]);
        store.Record(T0.AddSeconds(10), [Reading("96.0.32", 47)]); // закрывает бакет T0

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, sensorIds: null);

        var sensor = Assert.Single(result.Sensors);
        Assert.Equal("96.0.32", sensor.Id);
        Assert.Equal(SensorKind.Temperature, sensor.Kind);

        var series = Assert.Single(result.Series);
        var point = Assert.Single(series.Points);
        Assert.Equal((double)T0.ToUnixTimeMilliseconds(), point[0]);
        Assert.Equal(45, point[1], tolerance: 1e-9);
    }

    [Fact]
    public void RecordIgnoresEmptySnapshot()
    {
        var store = CreateStore();

        store.Record(T0, []);

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, sensorIds: null);
        Assert.Empty(result.Sensors);
        Assert.Empty(result.Series);
    }

    [Fact]
    public void MetadataSurvivesSensorDisappearing()
    {
        // Сенсор исчез из снимков, но API обязан уметь подписать его серию:
        // метаданные живут в реестре стора, а не в текущем снимке.
        var store = CreateStore();

        store.Record(T0, [Reading("96.0.32", 45), Reading("96.0.33", 30)]);
        store.Record(T0.AddSeconds(10), [Reading("96.0.33", 31)]);

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, sensorIds: null);

        Assert.Contains(result.Sensors, s => s.Id == "96.0.32");
        var series = Assert.Single(result.Series, s => s.Id == "96.0.32");
        Assert.Single(series.Points);
    }

    [Fact]
    public async Task StopAsyncFlushesOpenBucketToCsv()
    {
        var store = CreateStore();

        store.Record(T0.AddSeconds(3), [Reading("96.0.32", 45)]);
        await store.StopAsync(CancellationToken.None); // закрытие открытого бакета + flush

        var file = Assert.Single(System.IO.Directory.GetFiles(store.HistoryDirectory, "sensor-*.csv"));
        var lines = File.ReadAllLines(file).Where(l => !l.StartsWith("timestamp", StringComparison.Ordinal)).ToList();

        var parts = Assert.Single(lines).Split(';');
        Assert.Equal("96.0.32", parts[1]);
        Assert.Equal(45, double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture), tolerance: 1e-9);
    }

    [Fact]
    public async Task TailLoadRestoresHistoryAfterRestart()
    {
        var store1 = CreateStore();
        store1.Record(T0, [Reading("96.0.32", 45)]);
        store1.Record(T0.AddSeconds(10), [Reading("96.0.32", 46)]); // закрывает бакет T0
        await store1.StopAsync(CancellationToken.None);               // фляш бакета T0+10

        // Новый экземпляр читает файлы с нуля — как после перезапуска службы.
        var store2 = CreateStore();
        await store2.StartAsync(CancellationToken.None);

        // Метаданные серируются первым снимком (CSV имён не хранит): после этого
        // точки, загруженные с диска, становятся доступны API.
        store2.Record(T0.AddMinutes(5), [Reading("96.0.32", 50)]);

        var result = store2.Query(T0.AddMinutes(-1), T0.AddMinutes(10), 10, sensorIds: null);

        var series = Assert.Single(result.Series);
        var points = series.Points;
        Assert.Equal(2, points.Count); // бакет T0+5 мин ещё не закрыт
        Assert.Equal(45, points[0][1], tolerance: 1e-9);
        Assert.Equal(46, points[1][1], tolerance: 1e-9);

        await store2.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TailLoadSkipsBrokenLines()
    {
        var store = CreateStore();
        // Имя файла — дата внутри окна retention относительно подменных часов.
        File.WriteAllText(
            Path.Combine(store.HistoryDirectory, "sensor-20261206.csv"),
            string.Join('\n',
                "timestamp;sensorId;value",
                "2026-12-06T18:00:00+05:00;96.0.32;45", // корректная строка
                "garbage",                              // пропустить
                "2026-12-06T18:00:10+05:00;96.0.32",    // пропустить: колонок меньше
                "2026-12-06T18:00:20+05:00;96.0.32;abc", // пропустить: значение не число
                "2026-12-06T18:00:30"));                  // пропустить: нет смещения

        await store.StartAsync(CancellationToken.None);

        // Метаданные серируются первым снимком (CSV имён не хранит).
        store.Record(T0.AddMinutes(5), [Reading("96.0.32", 99)]);

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, sensorIds: null);
        var series = Assert.Single(result.Series);
        var point = Assert.Single(series.Points);
        Assert.Equal(45, point[1], tolerance: 1e-9);

        await store.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TailLoadSkipsRowsOlderThanLastTimestamp()
    {
        // Шаг системных часов назад: строка старше последнего принятого
        // таймстемпа сенсора пропускается, ring не перемешивается.
        var store = CreateStore();
        File.WriteAllText(
            Path.Combine(store.HistoryDirectory, "sensor-20261206.csv"),
            string.Join('\n',
                "2026-12-06T18:00:20+05:00;96.0.32;1",
                "2026-12-06T18:00:00+05:00;96.0.32;99"));

        await store.StartAsync(CancellationToken.None);

        // Метаданные серируются первым снимком (CSV имён не хранит).
        store.Record(T0.AddMinutes(5), [Reading("96.0.32", 99)]);

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, sensorIds: null);
        var series = Assert.Single(result.Series);
        var point = Assert.Single(series.Points);
        Assert.Equal(1, point[1], tolerance: 1e-9);

        await store.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void RetentionDeletesOnlyFullyExpiredFiles()
    {
        var store = CreateStore();
        foreach (var name in new[] { "sensor-20261204.csv", "sensor-20261205.csv", "sensor-20261206.csv" })
            File.WriteAllText(Path.Combine(store.HistoryDirectory, name), "x");

        store.SweepRetention(T0); // cutoff-дата: 2026-12-05

        Assert.False(File.Exists(Path.Combine(store.HistoryDirectory, "sensor-20261204.csv")));
        Assert.True(File.Exists(Path.Combine(store.HistoryDirectory, "sensor-20261205.csv"))); // вчерашний нужен tail-загрузке
        Assert.True(File.Exists(Path.Combine(store.HistoryDirectory, "sensor-20261206.csv")));
    }

    [Fact]
    public void RingEvictsSensorAfter24HoursButKeepsMetadata()
    {
        var store = CreateStore();

        store.Record(T0, [Reading("96.0.32", 45)]);
        store.Record(T0.AddSeconds(10), [Reading("96.0.33", 30)]); // закрывает бакет T0 сенсора 96.0.32

        store.SweepRetention(T0.AddHours(25)); // 96.0.32 не встречался сутки

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, sensorIds: null);

        // Метаданные сохраняются (API подписывает серию), ring-данные вытеснены.
        Assert.Contains(result.Sensors, s => s.Id == "96.0.32");
        var series = Assert.Single(result.Series, s => s.Id == "96.0.32");
        Assert.Empty(series.Points);
    }

    [Fact]
    public void QueryIgnoresUnknownSensorIds()
    {
        var store = CreateStore();

        store.Record(T0, [Reading("96.0.32", 45), Reading("96.0.33", 30)]);
        store.Record(T0.AddSeconds(10), [Reading("96.0.33", 31)]);

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, ["zzz", "96.0.32"]);

        var sensor = Assert.Single(result.Sensors);
        Assert.Equal("96.0.32", sensor.Id);
        var series = Assert.Single(result.Series);
        Assert.Equal("96.0.32", series.Id);
    }

    [Fact]
    public void QueryAggregatesCoarserInterval()
    {
        var store = CreateStore();

        store.Record(T0, [Reading("96.0.32", 40)]);
        store.Record(T0.AddSeconds(5), [Reading("96.0.32", 50)]);  // тот же бакет: среднее 45
        store.Record(T0.AddSeconds(10), [Reading("96.0.32", 60)]); // закрывает бакет T0
        store.Record(T0.AddSeconds(20), [Reading("96.0.32", 70)]); // закрывает бакет T0+10

        // Интервал 30 с: оба бакета попадают в одну группу — среднее (45 + 60) / 2.
        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 30, sensorIds: null);

        var series = Assert.Single(result.Series);
        var point = Assert.Single(series.Points);
        Assert.Equal((double)T0.ToUnixTimeMilliseconds(), point[0]);
        Assert.Equal(52.5, point[1], tolerance: 1e-9);
    }

    public void Dispose()
    {
        try { System.IO.Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }
}