namespace FanControl.Service.Tests;

/// <summary>
/// Детерминированные часы. TimeProvider — часть базового фреймворка с .NET 8,
/// поэтому фейку нужны только два абстрактных члена; какие-либо пакеты не нужны.
/// </summary>
public sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(5));

    public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();

    public override long GetTimestamp() => _now.ToUnixTimeMilliseconds();

    public void Advance(TimeSpan delta) => _now = _now.Add(delta);

    public void Set(DateTimeOffset value) => _now = value;
}