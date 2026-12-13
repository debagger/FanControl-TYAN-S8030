namespace FanControl.Service.Tests;

/// <summary>
/// Layout of snapshots into 10-second buckets. The logic is pure, time arrives
/// as a parameter — checked without clocks, files, and waiting.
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

        // Moment not on a bucket boundary: the anchor stays the start of the 10-second interval.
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
        // IPMI-down scenario: no new snapshots, but the bucket boundary passed —
        // the bucket must close, otherwise it is invisible to the API.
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

        // Clock stepped back (NTP): snapshot ignored, order not broken.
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
        // periodSeconds = 60: a snapshot once a minute. Empty 10-second buckets
        // are not created — history keeps holes, not zero buckets.
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0, Snapshot(("a", 1)));

        var closed = aggregator.FlushClosed(T0.AddSeconds(60));
        Assert.NotNull(closed);
        Assert.Single(closed.Values);
    }

    [Fact]
    public void PartialSnapshotOnlyAffectsMissingSensors()
    {
        // Snapshot from 1 of 2 sensors: the missing sensor does not enter the bucket —
        // the hole is only in its chronology, the other series are unaffected.
        var aggregator = new HistoryAggregator();
        aggregator.Add(T0, Snapshot(("a", 1), ("b", 2)));
        aggregator.Add(T0.AddSeconds(10), Snapshot(("a", 3)));

        var closed = aggregator.FlushClosed(T0.AddSeconds(20));
        Assert.NotNull(closed);
        Assert.Equal(new[] { "a" }, closed.Values.Keys);
    }
}