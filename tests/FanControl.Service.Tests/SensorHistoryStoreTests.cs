using FanControl.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace FanControl.Service.Tests;

/// <summary>
/// History store: ring buffer, metadata registry, CSV, tail loading, retention.
/// Temporary directory and substituted clock — as in SettingsStoreTests: the real
/// %ProgramData% is not touched, no sleeping or waiting.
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
        store.Record(T0.AddSeconds(10), [Reading("96.0.32", 47)]); // closes bucket T0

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
        // The sensor disappeared from snapshots, but the API must be able to label its series:
        // metadata lives in the store registry, not in the current snapshot.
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
        await store.StopAsync(CancellationToken.None); // closing the open bucket + flush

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
        store1.Record(T0.AddSeconds(10), [Reading("96.0.32", 46)]); // closes bucket T0
        await store1.StopAsync(CancellationToken.None);               // flush of bucket T0+10

        // A new instance reads the files from scratch — as after a service restart.
        var store2 = CreateStore();
        await store2.StartAsync(CancellationToken.None);

        // Metadata is serialized by the first snapshot (CSV stores no names): after this
        // points loaded from disk become available to the API.
        store2.Record(T0.AddMinutes(5), [Reading("96.0.32", 50)]);

        var result = store2.Query(T0.AddMinutes(-1), T0.AddMinutes(10), 10, sensorIds: null);

        var series = Assert.Single(result.Series);
        var points = series.Points;
        Assert.Equal(2, points.Count); // bucket T0+5 min is not closed yet
        Assert.Equal(45, points[0][1], tolerance: 1e-9);
        Assert.Equal(46, points[1][1], tolerance: 1e-9);

        await store2.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TailLoadSkipsBrokenLines()
    {
        var store = CreateStore();
        // File name — a date inside the retention window relative to the substituted clock.
        File.WriteAllText(
            Path.Combine(store.HistoryDirectory, "sensor-20261206.csv"),
            string.Join('\n',
                "timestamp;sensorId;value",
                "2026-12-06T18:00:00+05:00;96.0.32;45", // valid line
                "garbage",                              // skip
                "2026-12-06T18:00:10+05:00;96.0.32",    // skip: fewer columns
                "2026-12-06T18:00:20+05:00;96.0.32;abc", // skip: value is not a number
                "2026-12-06T18:00:30"));                  // skip: no offset

        await store.StartAsync(CancellationToken.None);

        // Metadata is serialized by the first snapshot (CSV stores no names).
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
        // System clock step back: a line older than the sensor's last accepted
        // timestamp is skipped, the ring is not scrambled.
        var store = CreateStore();
        File.WriteAllText(
            Path.Combine(store.HistoryDirectory, "sensor-20261206.csv"),
            string.Join('\n',
                "2026-12-06T18:00:20+05:00;96.0.32;1",
                "2026-12-06T18:00:00+05:00;96.0.32;99"));

        await store.StartAsync(CancellationToken.None);

        // Metadata is serialized by the first snapshot (CSV stores no names).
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

        store.SweepRetention(T0); // cutoff date: 2026-12-05

        Assert.False(File.Exists(Path.Combine(store.HistoryDirectory, "sensor-20261204.csv")));
        Assert.True(File.Exists(Path.Combine(store.HistoryDirectory, "sensor-20261205.csv"))); // yesterday's is needed for tail loading
        Assert.True(File.Exists(Path.Combine(store.HistoryDirectory, "sensor-20261206.csv")));
    }

    [Fact]
    public void RingEvictsSensorAfter24HoursButKeepsMetadata()
    {
        var store = CreateStore();

        store.Record(T0, [Reading("96.0.32", 45)]);
        store.Record(T0.AddSeconds(10), [Reading("96.0.33", 30)]); // closes bucket T0 for sensor 96.0.32

        store.SweepRetention(T0.AddHours(25)); // 96.0.32 was not seen for a day

        var result = store.Query(T0.AddMinutes(-1), T0.AddMinutes(1), 10, sensorIds: null);

        // Metadata is kept (the API labels the series), ring data evicted.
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
        store.Record(T0.AddSeconds(5), [Reading("96.0.32", 50)]);  // same bucket: average 45
        store.Record(T0.AddSeconds(10), [Reading("96.0.32", 60)]); // closes bucket T0
        store.Record(T0.AddSeconds(20), [Reading("96.0.32", 70)]); // closes bucket T0+10

        // Interval 30 s: both buckets fall into one group — average (45 + 60) / 2.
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