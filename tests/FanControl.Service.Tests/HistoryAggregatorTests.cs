namespace FanControl.Service.Tests;

/// <summary>
/// Раскладка снимков по 10-секундным бакетам. Логика чистая, время приходит
/// параметром — проверяется без часов, файлов и ожидания.
/// </summary>
public sealed class HistoryAggregatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(5));

    private static IReadOnlyDictionary<string, double> Snapshot(params (string Id, double Value)[] values) =>
        values.ToDictionary(v => v.Id, v => v.Value);

    [Fact]
    public void BucketsAreAlignedToWallClock()
    {
        var aggregator = new HistoryAggregator();

        // Момент не на границе бакета: якорем остаётся начало 10-секундного интервала.
        var closed = aggregator.Add(T0.AddSeconds(7), Snapshot(("a", 10)));
        Assert.Null(closed);

        closed = aggregator.Add(T0.AddSeconds(12), Snapshot(("a", 20)));
        Assert.NotNull(closed);
        Assert.Equal(HistoryAggregator.FloorToBucket(T0), closed.StartMs);
    }

    [Fact]
    public void SamplesInOneBucketAreAveraged()
    {
        var aggregator = new HistoryAggregator();

        aggregator.Add(T0, Snapshot(("a", 30)));
        aggregator.Add(T0.AddSeconds(5), Snapshot(("a", 32)));

        var closed = aggregator.FlushClosed(T0.AddSeconds(10));
        Assert.NotNull(closed);
        Assert.Equal(31, closed.Values["a"], tolerance: 1e-9);
    }

    [Fact]
    public void FlushClosedKeepsBucketOpenInsideTheInterval()
    {
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0, Snapshot(("a", 1)));

        Assert.Null(aggregator.FlushClosed(T0.AddSeconds(9)));
        Assert.True(aggregator.HasOpenBucket);
    }

    [Fact]
    public void NewSampleClosesPreviousBucket()
    {
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0, Snapshot(("a", 1)));

        var closed = aggregator.Add(T0.AddSeconds(10), Snapshot(("a", 2)));
        Assert.NotNull(closed);
        Assert.Equal(1, closed.Values["a"]);
    }

    [Fact]
    public void FlushClosedClosesStaleBucketWithoutNewSamples()
    {
        // Сценарий IPMI-down: новых снимков нет, но граница бакета прошла —
        // бакет должен закрыться, иначе он невидим для API.
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0, Snapshot(("a", 1)));

        Assert.Null(aggregator.FlushClosed(T0.AddSeconds(5)));

        var closed = aggregator.FlushClosed(T0.AddSeconds(15));
        Assert.NotNull(closed);
        Assert.Equal(1, closed.Values["a"]);
        Assert.False(aggregator.HasOpenBucket);
    }

    [Fact]
    public void ClockBackwardsIgnoresSample()
    {
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0.AddSeconds(20), Snapshot(("a", 1)));

        // Часы шагнули назад (NTP): снимок игнорируется, порядок не нарушается.
        aggregator.Add(T0.AddSeconds(5), Snapshot(("a", 99)));

        var closed = aggregator.FlushClosed(T0.AddSeconds(40));
        Assert.NotNull(closed);
        Assert.Equal(1, closed.Values["a"]);
    }

    [Fact]
    public void CloseOpenForcesPartialBucket()
    {
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0.AddSeconds(3), Snapshot(("a", 5)));

        var closed = aggregator.CloseOpen();
        Assert.NotNull(closed);
        Assert.Equal(HistoryAggregator.FloorToBucket(T0.AddSeconds(3)), closed.StartMs);
        Assert.False(aggregator.HasOpenBucket);
    }

    [Fact]
    public void SlowPeriodLeavesGapsInsteadOfEmptyBuckets()
    {
        // periodSeconds = 60: снимок раз в минуту. Пустые 10-секундные бакеты
        // не создаются — в истории остаются дыры, а не нулевые бакеты.
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0, Snapshot(("a", 1)));

        var closed = aggregator.FlushClosed(T0.AddSeconds(60));
        Assert.NotNull(closed);
        Assert.Single(closed.Values);
    }

    [Fact]
    public void PartialSnapshotOnlyAffectsMissingSensors()
    {
        // Снимок из 1 из 2 сенсоров: отсутствующий сенсор в бакет не попадает —
        // дыра только в его chronology, остальные ряды не страдают.
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0, Snapshot(("a", 1), ("b", 2)));
        aggregator.Add(T0.AddSeconds(10), Snapshot(("a", 3)));

        var closed = aggregator.FlushClosed(T0.AddSeconds(20));
        Assert.NotNull(closed);
        Assert.Equal(new[] { "a" }, closed.Values.Keys);
    }
}