using FanControl.Core;

namespace FanControl.Core.Tests;

/// <summary>
/// Setpoint calculation rules. The tests deliberately work without hardware: this is the
/// only layer that can be verified deterministically, and it is exactly what defines fan behavior.
/// </summary>
public sealed class FanControllerTests
{
    private static SensorReading Temp(string name, double value) => new()
    {
        Id = $"{name}(1.0.32)",
        Name = $"{name}(1.0.32)",
        Kind = SensorKind.Temperature,
        Value = value,
        Unit = "°C",
    };

    private static FanSettings Settings(
        double threshold = 70,
        double band = 0,
        double critical = 95,
        int min = 25,
        string sensor = "CPU_Tctl_Value") => new()
        {
            Channel = 0,
            Header = "CPU_FAN",
            MinPercent = min,
            CriticalC = critical,
            Sources = [new TemperatureSource { SensorName = sensor, ThresholdC = threshold, BandC = band }],
        };

    [Fact]
    public void BelowThreshold_DescendsToMinimum()
    {
        var controller = new FanController(Settings(threshold: 70), initialDutyPercent: 60);

        var decision = controller.Update([Temp("CPU_Tctl_Value", 50)], TimeSpan.FromSeconds(60));

        Assert.Equal(25, decision.DutyPercent);
        Assert.False(decision.Failsafe);
    }

    [Fact]
    public void ZeroBand_AboveThreshold_TargetsFullSpeed()
    {
        var controller = new FanController(Settings(threshold: 70, band: 0), initialDutyPercent: 25);

        var decision = controller.Update([Temp("CPU_Tctl_Value", 80)], TimeSpan.FromSeconds(60));

        Assert.Equal(100, decision.DutyPercent);
    }

    [Fact]
    public void SlewLimitsUpwardMovementPerTick()
    {
        var controller = new FanController(Settings(threshold: 70), initialDutyPercent: 25);

        // 1.7 %/s for 2 s = 3.4 % — it must not reach a hundred.
        var decision = controller.Update([Temp("CPU_Tctl_Value", 80)], TimeSpan.FromSeconds(2));

        Assert.Equal(28, decision.DutyPercent);

        // The target is already 100 %: this is exactly what the regulation scheme shows.
        Assert.Equal(100, decision.TargetPercent);
    }

    [Fact]
    public void BandProducesIntermediateTarget()
    {
        // Threshold 70, band 10, 74 °C -> 40 % of the band -> 25 + 0.4 * 75 = 55 %.
        var controller = new FanController(Settings(threshold: 70, band: 10), initialDutyPercent: 25);

        var decision = controller.Update([Temp("CPU_Tctl_Value", 74)], TimeSpan.FromSeconds(60));

        Assert.Equal(55, decision.DutyPercent);
    }

    [Fact]
    public void MissingSensor_TripsFailsafeImmediately()
    {
        var controller = new FanController(Settings(sensor: "CPU_Tctl_Value"), initialDutyPercent: 25);

        // The configured sensor is missing: this is not "cold", it is unknown.
        var decision = controller.Update([Temp("SYS_Air_Outlet", 40)], TimeSpan.Zero);

        Assert.True(decision.Failsafe);
        Assert.Equal(100, decision.DutyPercent);
        Assert.Contains("CPU_Tctl_Value", decision.Reason);
    }

    [Fact]
    public void CriticalTemperature_IgnoresSlew()
    {
        var controller = new FanController(Settings(threshold: 70, critical: 95), initialDutyPercent: 25);

        // Zero interval: smoothness must not get in the way of emergency cooling.
        var decision = controller.Update([Temp("CPU_Tctl_Value", 96)], TimeSpan.Zero);

        Assert.True(decision.Failsafe);
        Assert.Equal(100, decision.DutyPercent);
    }

    [Fact]
    public void UnknownInitialState_StartsAtFullSpeed()
    {
        // The actual duty at service start is unknown; descending must be slow,
        // not a sudden drop of cooling.
        var controller = new FanController(Settings());

        Assert.Equal(100, controller.CurrentDuty);
    }

    [Fact]
    public void HottestSourceWins()
    {
        var settings = new FanSettings
        {
            Channel = 0,
            Header = "CPU_FAN",
            MinPercent = 25,
            CriticalC = 95,
            Sources =
            [
                new TemperatureSource { SensorName = "CPU_Tctl_Value", ThresholdC = 70 },
                new TemperatureSource { SensorName = "DIMM_MOSFET_2", ThresholdC = 80 },
            ],
        };
        var controller = new FanController(settings, initialDutyPercent: 25);

        // Below its threshold the second sensor demands nothing, the first is already exceeded.
        var decision = controller.Update(
            [Temp("CPU_Tctl_Value", 72), Temp("DIMM_MOSFET_2", 60)],
            TimeSpan.FromSeconds(60));

        Assert.Equal(100, decision.DutyPercent);
        Assert.Equal(72.0, decision.HottestC!.Value);
    }

    [Fact]
    public void CriticalMustBeAboveEveryThreshold()
    {
        var broken = new FanSettings
        {
            Channel = 0,
            Header = "CPU_FAN",
            MinPercent = 25,
            CriticalC = 80,
            Sources = [new TemperatureSource { SensorName = "CPU_Tctl_Value", ThresholdC = 90 }],
        };

        // Otherwise the emergency protection would trigger before normal regulation.
        Assert.ThrowsAny<ArgumentException>(() => new FanController(broken, 25));
    }
}
