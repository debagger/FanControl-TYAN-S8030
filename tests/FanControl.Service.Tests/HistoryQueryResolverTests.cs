namespace FanControl.Service.Tests;

/// <summary>
/// Parsing of /api/history parameters. The endpoint only maps the error to 400, so
/// all clamp validation is checked here — without hosting and without new packages.
/// </summary>
public sealed class HistoryQueryResolverTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(5));

    [Fact]
    public void DefaultsToLastHour()
    {
        var (query, error) = HistoryQueryResolver.Parse(null, null, null, Now);

        Assert.Null(error);
        Assert.NotNull(query);
        Assert.Equal(Now.AddMinutes(-60), query!.From);
        Assert.Equal(Now, query.To);
        Assert.Equal(10, query.IntervalSeconds);
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(5, 10)]   // finer than the raw resolution — clamp, not 400
    [InlineData(10, 10)]
    [InlineData(30, 30)]
    public void IntervalIsClampedToRawResolution(int? requested, int expected)
    {
        var (query, error) = HistoryQueryResolver.Parse(null, null, requested, Now);

        Assert.Null(error);
        Assert.Equal(expected, query!.IntervalSeconds);
    }

    [Theory]
    [InlineData("2026-12-06T17:00:00+05:00")]
    [InlineData("2026-12-06T12:00:00Z")]
    [InlineData("2026-12-06T17:00:00.1234567+05:00")] // roundtrip fractional part
    [InlineData("2026-12-06T12:54:53.951Z")]        // client Date.toISOString() format (17:54:53+05 — earlier than Now)
    [InlineData("2026-12-06T12:00:00.5+00:00")]     // single fractional digit
    [InlineData("  2026-12-06T17:00:00+05:00  ")]     // spaces are trimmed
    public void OffsetRequiredFormatsAreAccepted(string from)
    {
        var (query, error) = HistoryQueryResolver.Parse(from, null, null, Now);

        Assert.Null(error);
        Assert.NotNull(query);
    }

    [Theory]
    [InlineData("2026-12-06T17:00:00")]   // no offset — 400, no local-zone magic
    [InlineData("yesterday")]
    [InlineData("2026-13-45T17:00:00+05:00")]
    public void FormatsWithoutOffsetOrWithGarbageAreRejected(string from)
    {
        var (query, error) = HistoryQueryResolver.Parse(from, null, null, Now);

        Assert.Null(query);
        Assert.NotNull(error);
    }

    [Fact]
    public void ToBeforeFromIsRejected()
    {
        var (query, error) = HistoryQueryResolver.Parse(
            "2026-12-06T17:00:00+05:00", "2026-12-06T16:00:00+05:00", null, Now);

        Assert.Null(query);
        Assert.NotNull(error);
    }

    [Fact]
    public void ToEqualFromIsValid()
    {
        var (query, error) = HistoryQueryResolver.Parse(
            "2026-12-06T17:00:00+05:00", "2026-12-06T17:00:00+05:00", null, Now);

        Assert.Null(error);
        Assert.NotNull(query);
        Assert.Equal(query!.From, query.To);
    }

    [Fact]
    public void FromOnlyExtendsToNow()
    {
        var (query, error) = HistoryQueryResolver.Parse("2026-12-06T17:30:00+05:00", null, null, Now);

        Assert.Null(error);
        Assert.Equal(Now, query!.To);
    }

    [Fact]
    public void ToOnlyTakesDefaultWindowBackwards()
    {
        var (query, error) = HistoryQueryResolver.Parse(null, "2026-12-06T17:00:00+05:00", null, Now);

        Assert.Null(error);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 16, 0, 0, TimeSpan.FromHours(5)), query!.From);
    }
}