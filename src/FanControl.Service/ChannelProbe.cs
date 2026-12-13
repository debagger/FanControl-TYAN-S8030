using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>Result of a channel check.</summary>
public sealed record ProbeResult(FanCapability Capability, int? RpmHigh, int? RpmLow, string Message);

/// <summary>
/// Checks whether the fan reacts to duty.
/// <para>
/// The board does not report what is plugged into the header. A 3-pin fan is powered
/// by voltage and does not respond to PWM, so the only reliable sign is
/// to change the duty and watch the tachometer.
/// </para>
/// <para>
/// The check is noisy and takes about twenty seconds, so it runs only
/// manually and only for a channel in manual mode: in auto mode the loop would override the setpoint.
/// At the end the saved manual duty is restored.
/// </para>
/// </summary>
public sealed class ChannelProbe(IpmiAccessor ipmi, SensorSampler sampler, ILogger<ChannelProbe> logger)
{
    private const int HighDuty = 100;
    private const int LowDuty = 30;

    /// <summary>Pause after a setpoint change: RPM telemetry lags by 2–6 s.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(9);

    public async Task<ProbeResult> RunAsync(FanConfig fan, CancellationToken cancellationToken)
    {
        var transport = ipmi.TryGetTransport()
            ?? throw new IpmiUnavailableException(ipmi.Error ?? "IPMI unavailable");

        var actuator = new OemFanActuator(transport);

        int? ReadRpm()
        {
            var readings = sampler.Get(TimeSpan.FromSeconds(6));
            var sensor = readings.FirstOrDefault(r =>
                r.Kind == SensorKind.Rpm &&
                string.Equals(SensorNaming.Normalize(r.Name), fan.Header, StringComparison.OrdinalIgnoreCase));

            return sensor is null ? null : (int)Math.Round(sensor.Value);
        }

        logger.LogInformation("Channel check {Channel} ({Header})", fan.Channel, fan.Header);

        try
        {
            actuator.SetDuty(fan.Channel, HighDuty);
            await Task.Delay(Settle, cancellationToken);
            var rpmHigh = ReadRpm();

            actuator.SetDuty(fan.Channel, LowDuty);
            await Task.Delay(Settle, cancellationToken);
            var rpmLow = ReadRpm();

            if (rpmHigh is null or 0)
            {
                return new ProbeResult(
                    FanCapability.NoFan,
                    rpmHigh,
                    rpmLow,
                    "RPM cannot be read: no fan on the channel or the sensor does not respond.");
            }

            // Tolerance 15 %: the tachometer is noisy, and a 3-pin fan keeps its RPM
            // practically unchanged.
            var responded = rpmLow is not null && rpmLow <= rpmHigh * 0.85;

            return responded
                ? new ProbeResult(FanCapability.Controllable, rpmHigh, rpmLow,
                    $"Channel is controllable: {rpmHigh} → {rpmLow} rpm at 100 → {LowDuty} %.")
                : new ProbeResult(FanCapability.NotControllable, rpmHigh, rpmLow,
                    $"RPM did not change ({rpmHigh} → {rpmLow} rpm): probably a 3-pin fan or PWM is not connected.");
        }
        finally
        {
            var restore = Math.Clamp(fan.ManualPercent, 0, 100);
            var result = actuator.SetDuty(fan.Channel, restore);
            logger.LogInformation(
                "Channel check {Channel} completed, restored {Duty}% (CC=0x{Code:X2})",
                fan.Channel, restore, result.CompletionCode);
        }
    }
}
