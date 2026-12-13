namespace FanControl.Core;

/// <summary>
/// Normalization of BMC sensor names.
/// <para>
/// The CIM provider returns names like <c>CPU_Tctl_Value(1.0.32)</c>, where the sensor
/// address is encoded in parentheses. In the configuration the user sees a meaningful name
/// without parentheses, so comparison goes by the normalized form.
/// </para>
/// </summary>
public static class SensorNaming
{
    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var paren = name.IndexOf('(');
        return (paren < 0 ? name : name[..paren]).Trim();
    }
}

/// <summary>
/// One temperature source for a fan: a sensor and its upper threshold.
/// </summary>
public sealed record TemperatureSource
{
    public required string SensorName { get; init; }

    /// <summary>Threshold above which the fan starts raising RPM.</summary>
    public required double ThresholdC { get; init; }

    /// <summary>
    /// Width of the proportional band above the threshold, °C.
    /// <para>
    /// <c>0</c> — a step: once the threshold is exceeded, the target is 100 %. Above zero —
    /// the target grows linearly from <see cref="FanSettings.MinPercent"/> to 100 % over this
    /// interval, which gives stable intermediate RPM instead of the limit cycle
    /// "minimum → 100 % → minimum".
    /// </para>
    /// </summary>
    public double BandC { get; init; }
}

/// <summary>Settings of one controlled fan.</summary>
public sealed class FanSettings
{
    public required int Channel { get; init; }
    public required string Header { get; init; }

    /// <summary>Duty the fan drops to when all sensors are below their thresholds.</summary>
    public int MinPercent { get; init; } = 25;

    /// <summary>Ramp-up rate, %/s. 1.7 %/s corresponds to full travel in a minute.</summary>
    public double RampUpPercentPerSecond { get; init; } = 1.7;

    /// <summary>Ramp-down rate, %/s. Slower than the ramp-up: BMC telemetry lags by 2–6 s.</summary>
    public double RampDownPercentPerSecond { get; init; } = 0.85;

    /// <summary>At this temperature the fan goes to 100 % instantly, bypassing the smoothness.</summary>
    public double CriticalC { get; init; } = 95;

    public IReadOnlyList<TemperatureSource> Sources { get; init; } = [];

    public void Validate()
    {
        if (Channel < 0) throw new ArgumentOutOfRangeException(nameof(Channel), Channel, "Channel cannot be negative");
        if (MinPercent is < 0 or > 99) throw new ArgumentOutOfRangeException(nameof(MinPercent), MinPercent, "Minimum must be 0..99");
        if (RampUpPercentPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(RampUpPercentPerSecond), "Ramp-up rate must be positive");
        if (RampDownPercentPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(RampDownPercentPerSecond), "Ramp-down rate must be positive");

        foreach (var source in Sources)
        {
            if (string.IsNullOrWhiteSpace(source.SensorName))
                throw new ArgumentException("A temperature source must have a sensor name", nameof(Sources));
            if (source.BandC < 0)
                throw new ArgumentOutOfRangeException(nameof(Sources), $"Band of sensor {source.SensorName} cannot be negative");

            // The critical threshold must be above the working one, otherwise the protection
            // would trigger before normal regulation and the meaning of the thresholds would be lost.
            if (CriticalC <= source.ThresholdC)
                throw new ArgumentException(
                    $"Critical temperature {CriticalC} °C must be above the threshold {source.ThresholdC} °C of sensor {source.SensorName}",
                    nameof(Sources));
        }
    }
}

/// <summary>The regulator's decision for one fan per tick.</summary>
/// <param name="DutyPercent">Actual duty after rate limiting.</param>
/// <param name="TargetPercent">Duty the regulator is heading to (<paramref name="DutyPercent"/> catches up to it).</param>
public sealed record FanDecision(
    int DutyPercent,
    bool Failsafe,
    string Reason,
    double? HottestC,
    int TargetPercent);

/// <summary>
/// Regulator of a single fan.
/// <para>
/// Target: the maximum over temperature sources. Below the threshold — minimum; above the
/// threshold — rise to 100 % (band = 0) or linear growth inside the band. The actual duty
/// changes no faster than the given rates, so "smoothness" is ensured by rate limiting,
/// not by smoothing the target.
/// </para>
/// <para>
/// The initial duty defaults to 100 %: at service start the actual state is unknown,
/// and it is safer to descend slowly than to drop cooling instantly.
/// </para>
/// </summary>
public sealed class FanController
{
    private readonly FanSettings _settings;
    private double _current;

    public FanController(FanSettings settings, double initialDutyPercent = 100)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        _settings = settings;
        _current = Math.Clamp(initialDutyPercent, settings.MinPercent, 100);
    }

    public FanSettings Settings => _settings;

    public int CurrentDuty => (int)Math.Round(_current, MidpointRounding.AwayFromZero);

    public FanDecision Update(IReadOnlyList<SensorReading> readings, TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(readings);

        // A missing selected sensor means "we do not know what is up with the component".
        // This is not a reason to consider it cold: go to full RPM.
        var missing = new List<string>();
        double? hottest = null;
        var target = _settings.MinPercent;

        foreach (var source in _settings.Sources)
        {
            var reading = FindReading(readings, source.SensorName);
            if (reading is null || !double.IsFinite(reading.Value))
            {
                missing.Add(source.SensorName);
                continue;
            }

            if (hottest is null || reading.Value > hottest) hottest = reading.Value;
            target = Math.Max(target, TargetPercent(source, reading.Value));
        }

        if (missing.Count > 0)
        {
            _current = 100;
            return new FanDecision(100, true, $"no data: {string.Join(", ", missing)}", hottest, 100);
        }

        if (hottest is { } critical && critical >= _settings.CriticalC)
        {
            _current = 100;
            return new FanDecision(100, true, $"critical temperature {critical:0.#} °C", hottest, 100);
        }

        var boundedTarget = Math.Clamp(target, _settings.MinPercent, 100);
        var previous = _current;
        _current = ApplySlew(previous, boundedTarget, elapsed);

        var duty = CurrentDuty;
        var reason = hottest is { } t
            ? $"{t:0.#} °C -> {duty}%"
            : $"no sources -> {duty}%";

        return new FanDecision(duty, false, reason, hottest, boundedTarget);
    }

    /// <summary>Target duty for one temperature source.</summary>
    internal int TargetPercent(TemperatureSource source, double temperatureC)
    {
        if (temperatureC <= source.ThresholdC) return _settings.MinPercent;
        if (source.BandC <= 0) return 100;

        var ratio = Math.Clamp((temperatureC - source.ThresholdC) / source.BandC, 0, 1);
        return (int)Math.Round(_settings.MinPercent + ratio * (100 - _settings.MinPercent));
    }

    private double ApplySlew(double current, double target, TimeSpan elapsed)
    {
        var seconds = Math.Max(0, elapsed.TotalSeconds);

        if (target > current)
        {
            var step = _settings.RampUpPercentPerSecond * seconds;
            return Math.Min(target, current + step);
        }

        var down = _settings.RampDownPercentPerSecond * seconds;
        return Math.Max(target, current - down);
    }

    private static SensorReading? FindReading(IReadOnlyList<SensorReading> readings, string sensorName)
    {
        foreach (var reading in readings)
        {
            if (reading.Kind != SensorKind.Temperature) continue;
            if (string.Equals(SensorNaming.Normalize(reading.Name), sensorName, StringComparison.OrdinalIgnoreCase))
                return reading;
        }

        return null;
    }
}
