namespace FanControl.Core;

/// <summary>What a reading physically measures. Drives scaling and UI grouping.</summary>
public enum SensorKind
{
    Unknown = 0,
    Temperature,
    Rpm,
    Voltage,
    Power,
}

/// <summary>
/// One sensor sample in engineering units.
/// <para>
/// <see cref="Value"/> is already scaled: raw * 10^modifier. The unscaled value is kept in
/// <see cref="RawValue"/> because the BMC expresses thresholds in the same raw units.
/// </para>
/// </summary>
public sealed record SensorReading
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required SensorKind Kind { get; init; }
    public required double Value { get; init; }
    public required string Unit { get; init; }
    public double? CriticalHigh { get; init; }
    public double? CriticalLow { get; init; }

    /// <summary>IPMI sensor number, when the source can supply it. Null for non-IPMI sources.</summary>
    public int? SensorNumber { get; init; }

    public double RawValue { get; init; }
    public int UnitModifier { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>A source of sensor samples. Implementations may be slow; callers poll them.</summary>
public interface ISensorSource
{
    string Name { get; }

    IReadOnlyList<SensorReading> Read(CancellationToken cancellationToken = default);
}
