using FanControl.Ipmi;
using Microsoft.Extensions.Logging.Abstractions;

namespace FanControl.Service.Tests;

/// <summary>
/// SEL journal in the service memory: primary fill, incremental reads of new records,
/// re-read on journal reset, watchers, and resilience to transport failures.
/// </summary>
public sealed class SelJournalCacheTests
{
    private static readonly TimeSpan TestPoll = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan TestFailurePause = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task FillsJournalAndBecomesReady()
    {
        var transport = new FakeTransport { Info = InfoResponse(5) };
        EnqueueRecords(transport, 5, startId: 1);

        var cache = NewCache(transport);
        await cache.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => cache.Snapshot().State == SelCacheState.Ready);

        var snapshot = cache.Snapshot();
        Assert.Equal(5, snapshot.CachedCount);
        Assert.Equal((ushort)5, snapshot.LastRecordId);
        Assert.Equal([1, 2, 3, 4, 5], cache.Slice(0, 100).Select(r => r.RecordId));

        await cache.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PollsOnlyNewRecords()
    {
        var transport = new FakeTransport { Info = InfoResponse(5) };
        EnqueueRecords(transport, 5, startId: 1);

        var watcher = new RecordingWatcher();
        var cache = new SelJournalCache(
            () => transport, NullLogger<SelJournalCache>.Instance, [watcher], TestPoll);
        await cache.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => cache.Snapshot().State == SelCacheState.Ready);
        Assert.Equal(5, cache.Snapshot().CachedCount);

        // Journal grew by two records: only them should be read incrementally.
        transport.Info = InfoResponse(7);
        transport.Entries.Enqueue(EntryResponse(6, 7, 1783495200));
        transport.Entries.Enqueue(EntryResponse(7, 0xFFFF, 1783495210));

        await WaitUntilAsync(() => cache.Snapshot().CachedCount == 7);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7], cache.Slice(0, 100).Select(r => r.RecordId));
        Assert.Equal(2, watcher.Batches.Count); // fill + one incremental read
        Assert.Equal(7, watcher.Batches.Sum(batch => batch.Count));

        await cache.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RescansWhenJournalShrinks()
    {
        var transport = new FakeTransport { Info = InfoResponse(5) };
        EnqueueRecords(transport, 5, startId: 1, timestamp: 1783495088);

        var cache = NewCache(transport);
        await cache.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => cache.Snapshot().State == SelCacheState.Ready);

        // Journal cleared and two records written again with different timestamps.
        transport.Info = InfoResponse(2);
        transport.Entries.Enqueue(EntryResponse(1, 2, 1796621573));
        transport.Entries.Enqueue(EntryResponse(2, 0xFFFF, 1796621574));

        await WaitUntilAsync(() =>
            cache.Snapshot().State == SelCacheState.Ready && cache.Snapshot().CachedCount == 2);

        var records = cache.Slice(0, 100);
        Assert.Equal(2, records.Count);
        Assert.All(records, r => Assert.Equal(1796621573u + (r.RecordId - 1), r.TimestampSeconds));

        await cache.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WatcherFailureDoesNotBreakCache()
    {
        var transport = new FakeTransport { Info = InfoResponse(5) };
        EnqueueRecords(transport, 5, startId: 1);

        var cache = new SelJournalCache(
            () => transport, NullLogger<SelJournalCache>.Instance, [new ThrowingWatcher()], TestPoll);
        await cache.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => cache.Snapshot().State == SelCacheState.Ready);

        Assert.Equal(5, cache.Snapshot().CachedCount);

        await cache.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RecoversAfterTransportFailure()
    {
        var transport = new FakeTransport { Info = InfoResponse(5) };
        EnqueueRecords(transport, 5, startId: 1);

        var attempts = 0;
        Func<IIpmiTransport?> factory = () =>
            Interlocked.Increment(ref attempts) <= 2 ? null : transport;

        var cache = new SelJournalCache(
            factory, NullLogger<SelJournalCache>.Instance, [], TestPoll, TestFailurePause);
        await cache.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => cache.Snapshot().State == SelCacheState.Ready);

        Assert.Equal(5, cache.Snapshot().CachedCount);

        await cache.StopAsync(CancellationToken.None);
    }

    private static SelJournalCache NewCache(FakeTransport transport) =>
        new(() => transport, NullLogger<SelJournalCache>.Instance, [], TestPoll);

    private static void EnqueueRecords(
        FakeTransport transport, int count, ushort startId, uint timestamp = 1783495088)
    {
        for (var i = 0; i < count; i++)
        {
            var id = (ushort)(startId + i);
            var next = i == count - 1 ? (ushort)0xFFFF : (ushort)(id + 1);
            transport.Entries.Enqueue(EntryResponse(id, next, timestamp + (uint)i));
        }
    }

    private static IpmiResponse InfoResponse(ushort entryCount)
    {
        var data = new byte[14];
        data[0] = 0x51;
        data[1] = (byte)(entryCount & 0xFF);
        data[2] = (byte)(entryCount >> 8);
        data[3] = 0x06;
        data[4] = 0x78;
        data[5] = 0x05;
        data[6] = 0x45;
        data[7] = 0x16;
        data[8] = 0x6B;
        data[9] = 0xB0;
        data[10] = 0xF9;
        data[11] = 0x4D;
        data[12] = 0x6A;
        data[13] = 0x0F;
        return new IpmiResponse(0x00, data);
    }

    private static IpmiResponse EntryResponse(ushort recordId, ushort nextId, uint timestamp)
    {
        var record = RecordBytes(recordId, timestamp, 0x10, 0xD1, 0x6F, 0x02);
        return new IpmiResponse(0x00, [(byte)(nextId & 0xFF), (byte)(nextId >> 8), .. record]);
    }

    private static byte[] RecordBytes(
        ushort recordId, uint timestamp, byte sensorType, byte sensorNumber,
        byte directionType, byte data1) =>
    [
        (byte)(recordId & 0xFF), (byte)(recordId >> 8), 0x02,
        (byte)(timestamp & 0xFF), (byte)(timestamp >> 8),
        (byte)(timestamp >> 16), (byte)(timestamp >> 24),
        0x20, 0x00, 0x04, sensorType, sensorNumber, directionType, data1, 0xFF, 0xFF,
    ];

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        Assert.True(condition(), "Cache state not reached within the allotted time");
    }

    /// <summary>Fake transport: response by command; records — from a queue.</summary>
    private sealed class FakeTransport : IIpmiTransport
    {
        public IpmiResponse Info = new(0x00, []);
        public readonly Queue<IpmiResponse> Entries = new();
        public List<byte[]> Requests { get; } = [];

        public IpmiResponse Send(byte netFunction, byte command, byte[]? requestData = null)
        {
            if (requestData is not null) Requests.Add(requestData);

            return command switch
            {
                0x40 => Info,
                0x48 => new IpmiResponse(0x00, [0x92, 0x7E, 0x16, 0x6B]),
                0x43 => Entries.Count > 0 ? Entries.Dequeue() : new IpmiResponse(0xFF, []),
                _ => new IpmiResponse(0xFF, []),
            };
        }

        public void Dispose() { }
    }

    private sealed class RecordingWatcher : ISelJournalWatcher
    {
        public List<List<SelRecord>> Batches { get; } = [];

        public void OnNewRecords(IReadOnlyList<SelRecord> records) => Batches.Add(records.ToList());
    }

    private sealed class ThrowingWatcher : ISelJournalWatcher
    {
        public void OnNewRecords(IReadOnlyList<SelRecord> records) =>
            throw new InvalidOperationException("watcher broken");
    }
}