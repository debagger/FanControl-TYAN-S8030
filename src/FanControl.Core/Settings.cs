using System.Text.Json.Nodes;

namespace FanControl.Core;

public enum FanMode
{
    /// <summary>The service does not control the channel; duty is set manually.</summary>
    Manual = 0,

    /// <summary>Duty is computed from temperature sources.</summary>
    Auto = 1,
}

/// <summary>
/// Result of a channel check: whether the fan reacts to a duty change.
/// <para>
/// Needed because the board cannot report what is plugged into the header: a 3-pin fan
/// spins from voltage and does not react to PWM, yet the interface would otherwise honestly
/// offer to control it.
/// </para>
/// </summary>
public enum FanCapability
{
    Unknown = 0,
    Controllable = 1,
    NotControllable = 2,
    NoFan = 3,
}

/// <summary>
/// Settings of one fan in the configuration file.
/// <para>
/// The mode is not switched by a separate flag: the presence of temperature sources is
/// itself the sign of auto regulation. This makes "auto without sources" or
/// "manual mode that the service overrides anyway" impossible.
/// </para>
/// </summary>
public sealed class FanConfig
{
    public int Channel { get; set; }
    public string Header { get; set; } = string.Empty;

    public FanMode Mode { get; set; } = FanMode.Manual;

    /// <summary>Duty in manual mode.</summary>
    public int ManualPercent { get; set; } = 50;

    public int MinPercent { get; set; } = 25;
    public double RampUpPercentPerSecond { get; set; } = 1.7;
    public double RampDownPercentPerSecond { get; set; } = 0.85;
    public double CriticalC { get; set; } = 95;

    public List<TemperatureSource> Sources { get; set; } = [];

    /// <summary>Filled by the channel check; unknown by default.</summary>
    public FanCapability Capability { get; set; } = FanCapability.Unknown;

    /// <summary>The fan is regulated automatically, and manual writes are forbidden for it.</summary>
    public bool IsAuto => Mode == FanMode.Auto && Sources.Count > 0;

    public FanSettings ToFanSettings() => new()
    {
        Channel = Channel,
        Header = Header,
        MinPercent = MinPercent,
        RampUpPercentPerSecond = RampUpPercentPerSecond,
        RampDownPercentPerSecond = RampDownPercentPerSecond,
        CriticalC = CriticalC,
        Sources = Sources,
    };
}

/// <summary>Contents of the settings file.</summary>
public sealed class FanControlSettings
{
    /// <summary>Regulation loop period, seconds.</summary>
    public int PeriodSeconds { get; set; } = 2;

    public List<FanConfig> Fans { get; set; } = [];

    /// <summary>
    /// Reserved for web-interface settings. The service stores this node as is
    /// and does not interpret it: the frontend may put anything here without changing the schema.
    /// </summary>
    public JsonObject Ui { get; set; } = [];

    /// <summary>Factory settings: all channels manual until the user configures auto.</summary>
    public static FanControlSettings CreateDefault() => new()
    {
        PeriodSeconds = 2,
        Fans = BoardProfile.TyanS8030().Channels
            .Select(c => new FanConfig
            {
                Channel = c.Channel,
                Header = c.Header,
                Mode = FanMode.Manual,
                ManualPercent = 100,
                MinPercent = 25,
            })
            .ToList(),
        Ui = [],
    };

    public void Validate()
    {
        if (PeriodSeconds is < 1 or > 60)
            throw new ArgumentOutOfRangeException(nameof(PeriodSeconds), PeriodSeconds, "Period must be 1..60 s");

        var seen = new HashSet<int>();
        foreach (var fan in Fans)
        {
            if (!seen.Add(fan.Channel))
                throw new ArgumentException($"Channel {fan.Channel} is specified twice", nameof(Fans));

            if (fan.ManualPercent is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(Fans), $"Duty of channel {fan.Channel} must be 0..100");

            // Domain-rule validation runs through the same code as in the loop.
            if (fan.IsAuto) fan.ToFanSettings().Validate();
        }
    }
}
