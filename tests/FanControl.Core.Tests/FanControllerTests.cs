using FanControl.Core;

namespace FanControl.Core.Tests;

/// <summary>
/// Правила расчёта уставки. Тесты намеренно работают без оборудования: это единственный
/// слой, который можно проверить детерминированно, и именно он задаёт поведение вентиляторов.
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

        // 1,7 %/с за 2 с = 3,4 % — до сотни добраться не должно.
        var decision = controller.Update([Temp("CPU_Tctl_Value", 80)], TimeSpan.FromSeconds(2));

        Assert.Equal(28, decision.DutyPercent);

        // Цель при этом уже 100 %: именно это показывает схема регулирования.
        Assert.Equal(100, decision.TargetPercent);
    }

    [Fact]
    public void BandProducesIntermediateTarget()
    {
        // Порог 70, полоса 10, 74 °C -> 40 % полосы -> 25 + 0,4 * 75 = 55 %.
        var controller = new FanController(Settings(threshold: 70, band: 10), initialDutyPercent: 25);

        var decision = controller.Update([Temp("CPU_Tctl_Value", 74)], TimeSpan.FromSeconds(60));

        Assert.Equal(55, decision.DutyPercent);
    }

    [Fact]
    public void MissingSensor_TripsFailsafeImmediately()
    {
        var controller = new FanController(Settings(sensor: "CPU_Tctl_Value"), initialDutyPercent: 25);

        // Датчик из настроек отсутствует: это не «холодно», это неизвестность.
        var decision = controller.Update([Temp("SYS_Air_Outlet", 40)], TimeSpan.Zero);

        Assert.True(decision.Failsafe);
        Assert.Equal(100, decision.DutyPercent);
        Assert.Contains("CPU_Tctl_Value", decision.Reason);
    }

    [Fact]
    public void CriticalTemperature_IgnoresSlew()
    {
        var controller = new FanController(Settings(threshold: 70, critical: 95), initialDutyPercent: 25);

        // Нулевой интервал: плавность не должна помешать аварийному охлаждению.
        var decision = controller.Update([Temp("CPU_Tctl_Value", 96)], TimeSpan.Zero);

        Assert.True(decision.Failsafe);
        Assert.Equal(100, decision.DutyPercent);
    }

    [Fact]
    public void UnknownInitialState_StartsAtFullSpeed()
    {
        // Фактическая скважность при старте службы неизвестна; спускаться надо медленно,
        // а не сбрасывать охлаждение скачком.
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

        // Ниже своего порога второй датчик ничего не требует, первый уже превышен.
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

        // Иначе аварийная защита срабатывала бы раньше обычного регулирования.
        Assert.ThrowsAny<ArgumentException>(() => new FanController(broken, 25));
    }
}
