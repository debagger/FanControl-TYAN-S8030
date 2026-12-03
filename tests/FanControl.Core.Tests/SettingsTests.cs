using FanControl.Core;

namespace FanControl.Core.Tests;

/// <summary>
/// Валидация настроек и признак «вентилятор под авторегулированием».
/// Ошибка в этих правилах означает, что служба либо начнёт управлять каналом, который
/// пользователь считал ручным, либо откажется работать с корректным конфигом.
/// </summary>
public sealed class SettingsTests
{
    private static FanConfig AutoFan(int channel = 0, double threshold = 70, double critical = 95) => new()
    {
        Channel = channel,
        Header = "CPU_FAN",
        Mode = FanMode.Auto,
        MinPercent = 25,
        CriticalC = critical,
        Sources = [new TemperatureSource { SensorName = "CPU_Tctl_Value", ThresholdC = threshold }],
    };

    [Fact]
    public void AutoRequiresModeAndSources()
    {
        Assert.True(AutoFan().IsAuto);

        var autoWithoutSources = new FanConfig { Channel = 0, Mode = FanMode.Auto };
        Assert.False(autoWithoutSources.IsAuto);

        var manualWithSources = new FanConfig
        {
            Channel = 0,
            Mode = FanMode.Manual,
            Sources = [new TemperatureSource { SensorName = "CPU_Tctl_Value", ThresholdC = 70 }],
        };
        Assert.False(manualWithSources.IsAuto);
    }

    [Fact]
    public void DefaultsCoverEveryBoardChannelAndStartManual()
    {
        var settings = FanControlSettings.CreateDefault();

        Assert.Equal(6, settings.Fans.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, settings.Fans.Select(f => f.Channel).Order());

        // По умолчанию служба не должна трогать ни один канал, пока его не настроили.
        Assert.All(settings.Fans, fan => Assert.False(fan.IsAuto));
        Assert.Contains(settings.Fans, fan => fan.Header == "CPU_FAN");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61)]
    public void PeriodMustStayInRange(int period)
    {
        var settings = FanControlSettings.CreateDefault();
        settings.PeriodSeconds = period;

        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => settings.Validate());
    }

    [Fact]
    public void DuplicateChannelIsRejected()
    {
        var settings = FanControlSettings.CreateDefault();
        settings.Fans.Add(new FanConfig { Channel = 0, Header = "duplicate" });

        Assert.ThrowsAny<ArgumentException>(() => settings.Validate());
    }

    [Fact]
    public void ManualPercentMustStayInRange()
    {
        var settings = FanControlSettings.CreateDefault();
        settings.Fans[0].ManualPercent = 150;

        Assert.ThrowsAny<ArgumentException>(() => settings.Validate());
    }

    [Fact]
    public void AutoFanWithCriticalBelowThresholdIsRejected()
    {
        var settings = FanControlSettings.CreateDefault();
        settings.Fans[0] = AutoFan(threshold: 90, critical: 85);

        // Иначе аварийная защита срабатывала бы раньше обычного регулирования.
        Assert.ThrowsAny<ArgumentException>(() => settings.Validate());
    }

    [Fact]
    public void ValidAutoConfigurationPasses()
    {
        var settings = FanControlSettings.CreateDefault();
        settings.Fans[0] = AutoFan();

        settings.Validate();
    }

    [Theory]
    [InlineData("CPU_Tctl_Value(1.0.32)", "CPU_Tctl_Value")]
    [InlineData("  SYS_Air_Outlet(49.0.32)  ", "SYS_Air_Outlet")]
    [InlineData("CPU_FAN", "CPU_FAN")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void SensorNamesAreNormalised(string? input, string expected)
    {
        Assert.Equal(expected, SensorNaming.Normalize(input));
    }
}
