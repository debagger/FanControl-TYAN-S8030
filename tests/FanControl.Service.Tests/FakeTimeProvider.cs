namespace FanControl.Service.Tests;

/// <summary>
/// Deterministic clock. TimeProvider is part of the base framework since .NET 8,
/// so the fake needs only two abstract members; no packages required.
/// </summary>
public sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(5));

    public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();

    public override long GetTimestamp() => _now.ToUnixTimeMilliseconds();

    public void Advance(TimeSpan delta) => _now = _now.Add(delta);

    public void Set(DateTimeOffset value) => _now = value;
}