namespace FanControl.Service.Tests;

/// <summary>
/// Разбор параметров /api/history. Endpoint только маппит ошибку в 400, поэтому
/// вся кламп-валидация проверяется здесь — без хостинга и без новых пакетов.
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
    [InlineData(5, 10)]   // мельче сырого разрешения — кламп, не 400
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
    [InlineData("2026-12-06T17:00:00.1234567+05:00")] // roundtrip-дробная часть
    [InlineData("2026-12-06T12:54:53.951Z")]        // формат Date.toISOString() клиента (17:54:53+05 — раньше Now)
    [InlineData("2026-12-06T12:00:00.5+00:00")]     // одна цифра дробной части
    [InlineData("  2026-12-06T17:00:00+05:00  ")]     // пробелы обрезаются
    public void OffsetRequiredFormatsAreAccepted(string from)
    {
        var (query, error) = HistoryQueryResolver.Parse(from, null, null, Now);

        Assert.Null(error);
        Assert.NotNull(query);
    }

    [Theory]
    [InlineData("2026-12-06T17:00:00")]   // без смещения — 400, магии локальной зоны не будет
    [InlineData("вчера")]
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