using FanControl.Core;

namespace FanControl.Service;

/// <summary>
/// Re-checking channels after service start.
/// <para>
/// A channel's capability can change while the service was not running: a 3-pin fan
/// was replaced with a 4-pin one, a fan was plugged into an empty header. The saved result
/// is then stale, and the interface would keep blocking control of a working channel.
/// </para>
/// <para>
/// Channels without a verdict and channels marked uncontrolled are checked. The first run
/// after installation fills the table in full (about twenty seconds per channel), afterwards
/// only blocked ones are re-checked — working channels need no touch, their check
/// would be audible at every boot. Channels under auto-regulation are not checked:
/// the loop owns the setpoint there.
/// </para>
/// </summary>
public sealed class StartupProbe(
    SettingsStore store,
    ChannelProbe probe,
    ILogger<StartupProbe> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Let the service come up and take the first sensor snapshot: the check needs RPM.
            await Task.Delay(StartupDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var candidates = store.Current.Fans
            .Where(f => !f.IsAuto &&
                        f.Capability is FanCapability.Unknown or FanCapability.NotControllable or FanCapability.NoFan)
            .ToList();

        if (candidates.Count == 0) return;

        logger.LogInformation("Channel check after startup: {Count}", candidates.Count);

        foreach (var fan in candidates)
        {
            if (stoppingToken.IsCancellationRequested) return;

            try
            {
                var result = await probe.RunAsync(fan, stoppingToken);
                fan.Capability = result.Capability;
                store.Replace(store.Current);

                logger.LogInformation(
                    "Channel {Channel} ({Header}): {Capability}",
                    fan.Channel, fan.Header, result.Capability);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // The check must not interfere with regulation: the next run will repeat.
                logger.LogWarning(ex, "Re-check of channel {Channel} failed", fan.Channel);
            }
        }
    }
}
