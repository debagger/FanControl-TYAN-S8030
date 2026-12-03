namespace FanControl.Core;

/// <summary>A point on a fan curve: at or above <see cref="TemperatureC"/>, request <see cref="DutyPercent"/>.</summary>
public readonly record struct CurvePoint(double TemperatureC, int DutyPercent);

/// <summary>
/// Piecewise-linear fan curve with clamped ends.
/// <para>
/// Deliberately raised at the top end: the curve never returns above <see cref="MaxDuty"/>
/// and never below <see cref="MinDuty"/>, so a badly authored curve cannot stall a fan.
/// </para>
/// </summary>
public sealed class FanCurve
{
    private readonly CurvePoint[] _points;

    public FanCurve(IEnumerable<CurvePoint> points, int minDuty = 0, int maxDuty = 100)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (minDuty is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(minDuty));
        if (maxDuty is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(maxDuty));
        if (minDuty > maxDuty) throw new ArgumentException("minDuty must not exceed maxDuty");

        _points = points.OrderBy(p => p.TemperatureC).ToArray();
        if (_points.Length == 0) throw new ArgumentException("A curve needs at least one point", nameof(points));

        foreach (var p in _points)
        {
            if (p.DutyPercent is < 0 or > 100)
                throw new ArgumentException($"Duty {p.DutyPercent} outside 0..100", nameof(points));
        }

        MinDuty = minDuty;
        MaxDuty = maxDuty;
    }

    public int MinDuty { get; }
    public int MaxDuty { get; }

    public int Evaluate(double temperatureC)
    {
        if (double.IsNaN(temperatureC)) throw new ArgumentException("Temperature must be a finite number", nameof(temperatureC));

        int duty;
        if (temperatureC <= _points[0].TemperatureC)
        {
            duty = _points[0].DutyPercent;
        }
        else if (temperatureC >= _points[^1].TemperatureC)
        {
            duty = _points[^1].DutyPercent;
        }
        else
        {
            duty = _points[1].DutyPercent;
            for (var i = 1; i < _points.Length; i++)
            {
                var a = _points[i - 1];
                var b = _points[i];
                if (temperatureC > b.TemperatureC) continue;

                var span = b.TemperatureC - a.TemperatureC;
                var t = span <= 0 ? 1.0 : (temperatureC - a.TemperatureC) / span;
                duty = (int)Math.Round(a.DutyPercent + t * (b.DutyPercent - a.DutyPercent));
                break;
            }
        }

        return Math.Clamp(duty, MinDuty, MaxDuty);
    }
}

/// <summary>
/// An independent regulation zone: a set of temperature sources and the curve they drive.
/// <para>
/// Within a zone the hottest valid source wins; across zones the highest duty wins.
/// Nothing is ever averaged - an average hides a single overheating component.
/// </para>
/// </summary>
public sealed class FanZone
{
    public required string Name { get; init; }
    public required FanCurve Curve { get; init; }

    /// <summary>Sensor names feeding this zone (matched against <see cref="SensorReading.Name"/>).</summary>
    public required IReadOnlyList<string> SourceNames { get; init; }

    /// <summary>At or above this temperature the zone trips failsafe, bypassing the curve.</summary>
    public double CriticalC { get; init; } = 95;
}

/// <summary>Result of one regulation tick.</summary>
public sealed record RegulationResult(int DutyPercent, bool Failsafe, string Reason, double? HottestTemperatureC)
{
    public static RegulationResult FailsafeResult(int duty, string reason) => new(duty, true, reason, null);
}

/// <summary>Turns temperatures into a duty, with slew limiting and failsafe handling.</summary>
public sealed class Regulator
{
    private readonly IReadOnlyList<FanZone> _zones;
    private readonly int _minDuty;
    private readonly int _failsafeDuty;
    private readonly int _maxFallPerTick;

    public Regulator(
        IReadOnlyList<FanZone> zones,
        int minDuty = 20,
        int failsafeDuty = 100,
        int maxFallPerTick = 5)
    {
        if (zones.Count == 0) throw new ArgumentException("At least one zone is required", nameof(zones));
        _zones = zones;
        _minDuty = minDuty;
        _failsafeDuty = failsafeDuty;
        _maxFallPerTick = Math.Max(1, maxFallPerTick);
    }

    /// <summary>Last duty handed out; used to limit how fast the fans may slow down.</summary>
    public int? LastDuty { get; private set; }

    public RegulationResult Evaluate(IReadOnlyList<SensorReading> readings, out double? hottest)
    {
        ArgumentNullException.ThrowIfNull(readings);
        hottest = null;

        var best = -1;
        var bestReason = "no data";
        var bestTemp = double.NegativeInfinity;

        foreach (var zone in _zones)
        {
            double? hottestInZone = null;
            foreach (var reading in readings)
            {
                if (reading.Kind != SensorKind.Temperature) continue;
                if (!zone.SourceNames.Contains(reading.Name)) continue;

                // A missing or non-finite reading is missing data, never "cold".
                if (!double.IsFinite(reading.Value)) continue;
                if (hottestInZone is null || reading.Value > hottestInZone) hottestInZone = reading.Value;
            }

            if (hottestInZone is null)
            {
                return RegulationResult.FailsafeResult(_failsafeDuty, $"zone '{zone.Name}': no valid temperature");
            }

            var temp = hottestInZone.Value;
            if (hottest is null || temp > hottest) hottest = temp;

            if (temp >= zone.CriticalC)
            {
                return RegulationResult.FailsafeResult(_failsafeDuty,
                    $"zone '{zone.Name}': {temp:0.#} C at or above critical {zone.CriticalC:0.#} C");
            }

            var duty = zone.Curve.Evaluate(temp);
            if (duty > best)
            {
                best = duty;
                bestTemp = temp;
                bestReason = $"zone '{zone.Name}': {temp:0.#} C -> {duty}%";
            }
        }

        var requested = Math.Clamp(best, _minDuty, 100);

        // Rise immediately, fall gently: the BMC's RPM telemetry lags by seconds, so a fast
        // downward slew would oscillate.
        if (LastDuty is { } last && requested < last - _maxFallPerTick)
        {
            requested = last - _maxFallPerTick;
        }

        LastDuty = requested;
        return new RegulationResult(requested, false, bestReason, bestTemp == double.NegativeInfinity ? null : bestTemp);
    }
}
