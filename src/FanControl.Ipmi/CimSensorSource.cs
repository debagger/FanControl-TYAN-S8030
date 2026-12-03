using System.Management;
using FanControl.Core;

namespace FanControl.Ipmi;

/// <summary>
/// Reads every BMC sensor through the Windows IPMI CIM provider
/// (<c>root\hardware:CIM_NumericSensor</c>).
/// <para>
/// This is much less work than parsing the SDR repository ourselves: the provider already
/// resolves sensor names, units, scaling and thresholds. Measured live on this machine
/// (values moved within one sample of a duty change), so it is suitable for a control loop.
/// </para>
/// <para>
/// Scaling: <c>value = CurrentReading * 10^UnitModifier</c>. Thresholds arrive in the same
/// raw units and are scaled with the same factor.
/// </para>
/// <para>
/// The provider returns nothing at all for a non-elevated caller, so the service must run as
/// LocalSystem (it does) or be launched elevated.
/// </para>
/// </summary>
public sealed class CimSensorSource : ISensorSource
{
    // CIM numeric sensor unit codes observed on the S8030.
    private const int UnitDegreesCelsius = 2;
    private const int UnitVolts = 5;
    private const int UnitWatts = 7;
    private const int UnitRpm = 19;

    public string Name => "BMC (CIM_NumericSensor)";

    public IReadOnlyList<SensorReading> Read(CancellationToken cancellationToken = default)
    {
        var readings = new List<SensorReading>(64);

        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"root\hardware"),
            new ObjectQuery("SELECT * FROM CIM_NumericSensor"));

        foreach (ManagementBaseObject instance in searcher.Get())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (instance)
            {
                var reading = TryMap(instance);
                if (reading is not null) readings.Add(reading);
            }
        }

        return readings;
    }

    private static SensorReading? TryMap(ManagementBaseObject instance)
    {
        var elementName = instance["ElementName"] as string;
        if (string.IsNullOrWhiteSpace(elementName)) return null;

        var currentReading = instance["CurrentReading"];
        if (currentReading is null) return null;

        double raw;
        try
        {
            raw = Convert.ToDouble(currentReading);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException)
        {
            return null;
        }

        if (!double.IsFinite(raw)) return null;

        var unitModifier = instance["UnitModifier"] is { } modifier ? Convert.ToInt32(modifier) : 0;
        var baseUnit = instance["BaseUnits"] is { } unit ? Convert.ToInt32(unit) : 0;
        var scale = Math.Pow(10, unitModifier);

        var deviceId = instance["DeviceID"] as string;

        return new SensorReading
        {
            Id = deviceId ?? elementName,
            Name = elementName,
            Kind = KindFromUnit(baseUnit),
            Value = raw * scale,
            RawValue = raw,
            UnitModifier = unitModifier,
            Unit = UnitName(baseUnit),
            CriticalHigh = ScaleThreshold(instance["UpperThresholdCritical"], scale),
            CriticalLow = ScaleThreshold(instance["LowerThresholdCritical"], scale),
            SensorNumber = SensorNumberFromDeviceId(deviceId),
            Timestamp = DateTimeOffset.UtcNow,
        };
    }

    private static double? ScaleThreshold(object? value, double scale)
    {
        if (value is null) return null;
        try
        {
            var raw = Convert.ToDouble(value);
            return double.IsFinite(raw) ? raw * scale : null;
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException)
        {
            return null;
        }
    }

    private static SensorKind KindFromUnit(int baseUnit) => baseUnit switch
    {
        UnitDegreesCelsius => SensorKind.Temperature,
        UnitRpm => SensorKind.Rpm,
        UnitVolts => SensorKind.Voltage,
        UnitWatts => SensorKind.Power,
        _ => SensorKind.Unknown,
    };

    private static string UnitName(int baseUnit) => baseUnit switch
    {
        UnitDegreesCelsius => "°C",
        UnitRpm => "RPM",
        UnitVolts => "В",
        UnitWatts => "Вт",
        _ => "?",
    };

    /// <summary>
    /// DeviceID looks like <c>96.0.32</c>; the leading component is the IPMI sensor number
    /// in decimal (96 == 0x60 == the CPU fan tachometer).
    /// </summary>
    private static int? SensorNumberFromDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;
        var dot = deviceId.IndexOf('.');
        var head = dot < 0 ? deviceId : deviceId[..dot];
        return int.TryParse(head, out var parsed) ? parsed : null;
    }
}
