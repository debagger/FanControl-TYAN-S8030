using System.Diagnostics;
using System.Globalization;
using System.Text;
using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>
/// Regulation loop: poll sensors, compute the setpoint, write the duty.
/// <para>
/// Runs from the moment the service starts — there is no separate "enable regulation".
/// Only fans with temperature sources are controlled; the service does not touch
/// the other channels at all, so manual settings are not overridden.
/// </para>
/// <para>
/// Every tick is written to CSV in <c>%ProgramData%\FanControl\logs</c>: this is the only
/// way to check in practice whether there are oscillations and to tune the band.
/// </para>
/// </summary>
public sealed class RegulationLoop(
    SettingsStore store,
    SensorSampler sampler,
    IpmiAccessor ipmi,
    RegulationRuntime runtime,
    ILogger<RegulationLoop> logger) : BackgroundService
{
    private readonly Dictionary<int, (FanConfig Config, FanController Controller)> _controllers = [];
    private readonly Dictionary<int, int> _lastWritten = [];
    private string? _csvPath;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Regulation loop started, log directory: {Directory}", store.LogDirectory);

        var sinceLastTick = Stopwatch.GetTimestamp();

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var elapsed = Stopwatch.GetElapsedTime(sinceLastTick);
                sinceLastTick = Stopwatch.GetTimestamp();

                var settings = store.Current;
                var period = TimeSpan.FromSeconds(Math.Clamp(settings.PeriodSeconds, 1, 60));
                var tickStart = Stopwatch.GetTimestamp();

                try
                {
                    Tick(settings, elapsed);
                }
                catch (Exception ex)
                {
                    // A single failed tick must not kill the loop: the fans will continue
                    // to be controlled on the next one.
                    logger.LogError(ex, "Regulation tick failure");
                    runtime.Report(new Dictionary<int, FanDecision>(), DateTimeOffset.Now, ex.Message, settings.PeriodSeconds);
                }

                // The period is counted from the tick start: reading sensors already ate part of the time.
                var remaining = period - Stopwatch.GetElapsedTime(tickStart);
                if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;

                try
                {
                    await Task.Delay(remaining, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            DriveToFullSpeed();
        }
    }

    private void Tick(FanControlSettings settings, TimeSpan elapsed)
    {
        var transport = ipmi.TryGetTransport();
        if (transport is null)
        {
            runtime.Report(new Dictionary<int, FanDecision>(), DateTimeOffset.Now, ipmi.Error, settings.PeriodSeconds);
            logger.LogWarning("IPMI unavailable, regulation skipped: {Error}", ipmi.Error);
            return;
        }

        // Reading all BMC sensors takes seconds, so the period is kept
        // as "tick start to next tick start", not "read + pause".
        var readings = sampler.Refresh();

        var actuator = new OemFanActuator(transport);
        var decisions = new Dictionary<int, FanDecision>();

        foreach (var fan in settings.Fans)
        {
            if (!fan.IsAuto) continue;

            var controller = GetController(fan);
            var decision = controller.Update(readings, elapsed);
            decisions[fan.Channel] = decision;

            // Write only on change: extra requests to the BMC on this firmware
            // are pointless and lengthen the tick.
            if (_lastWritten.TryGetValue(fan.Channel, out var written) && written == decision.DutyPercent)
                continue;

            var result = actuator.SetDuty(fan.Channel, decision.DutyPercent);
            if (result.IsSuccess)
            {
                _lastWritten[fan.Channel] = decision.DutyPercent;
            }
            else
            {
                logger.LogWarning("Write of channel {Channel} ({Duty}%) rejected by BMC: 0x{Code:X2}",
                    fan.Channel, decision.DutyPercent, result.CompletionCode);
            }
        }

        AppendCsv(decisions);
        runtime.Report(decisions, DateTimeOffset.Now, null, settings.PeriodSeconds);
    }

    private FanController GetController(FanConfig fan)
    {
        if (_controllers.TryGetValue(fan.Channel, out var existing) && ReferenceEquals(existing.Config, fan))
            return existing.Controller;

        // Settings changed: keep the current duty as the starting one, otherwise
        // editing a threshold would cause a jump to 100 %.
        var initial = _controllers.TryGetValue(fan.Channel, out var previous)
            ? previous.Controller.CurrentDuty
            : _lastWritten.TryGetValue(fan.Channel, out var last) ? last : 100;
        var controller = new FanController(fan.ToFanSettings(), initial);
        _controllers[fan.Channel] = (fan, controller);

        logger.LogInformation("Channel {Channel} ({Header}): auto-regulation, minimum {Min}%",
            fan.Channel, fan.Header, fan.MinPercent);

        return controller;
    }

    /// <summary>Service stop: leave the fans at full RPM, not "as it was".</summary>
    private void DriveToFullSpeed()
    {
        try
        {
            var transport = ipmi.TryGetTransport();
            if (transport is null) return;

            var actuator = new OemFanActuator(transport);
            foreach (var fan in store.Current.Fans.Where(f => f.IsAuto))
            {
                var result = actuator.SetDuty(fan.Channel, 100);
                logger.LogInformation("Stop: channel {Channel} -> 100% (CC=0x{Code:X2})", fan.Channel, result.CompletionCode);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to move fans to 100% on stop");
        }
    }

    private void AppendCsv(Dictionary<int, FanDecision> decisions)
    {
        if (decisions.Count == 0) return;

        try
        {
            _csvPath ??= Path.Combine(store.LogDirectory, $"control-{DateTime.Now:yyyyMMdd}.csv");

            var isNew = !File.Exists(_csvPath);
            var builder = new StringBuilder();

            if (isNew)
                builder.AppendLine("time;channel;duty;hottestC;failsafe;reason");

            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            foreach (var (channel, decision) in decisions)
            {
                builder.Append(stamp).Append(';')
                    .Append(channel).Append(';')
                    .Append(decision.DutyPercent).Append(';')
                    .Append(decision.HottestC?.ToString("0.0", CultureInfo.InvariantCulture) ?? string.Empty).Append(';')
                    .Append(decision.Failsafe ? 1 : 0).Append(';')
                    .Append(decision.Reason)
                    .AppendLine();
            }

            File.AppendAllText(_csvPath, builder.ToString());
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Regulation log unavailable");
        }
    }
}
