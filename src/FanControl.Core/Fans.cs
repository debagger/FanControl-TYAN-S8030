namespace FanControl.Core;

/// <summary>
/// Outcome of a PWM write.
/// <para>
/// A non-zero <see cref="CompletionCode"/> is a normal result, not an exception: the BMC
/// rejecting a write is information the caller needs (it may mean the channel is not
/// controllable on this firmware).
/// </para>
/// </summary>
public sealed record FanWriteResult(int Channel, int DutyPercent, byte CompletionCode)
{
    public bool IsSuccess => CompletionCode == 0;
}

/// <summary>
/// The actuator speaks only in (channel, duty). It must never be aware of which physical
/// fan sits on a channel - that mapping belongs to the board profile, so adding or
/// replacing a fan never requires changing this layer.
/// </summary>
public interface IFanActuator
{
    string Name { get; }

    /// <summary>Highest channel index this actuator accepts.</summary>
    int MaxChannel { get; }

    FanWriteResult SetDuty(int channel, int dutyPercent);

    /// <summary>Drive every supplied channel to a duty, best effort, reporting per-channel results.</summary>
    IReadOnlyList<FanWriteResult> SetAll(int dutyPercent, IEnumerable<int> channels);
}

/// <summary>
/// A PWM channel as described by the board profile.
/// <para>
/// <see cref="Controllable"/> starts optimistic and is demoted to false by capability
/// probing when a duty change produces no RPM response (the typical cause is a 3-pin fan
/// on a 4-pin header, where PWM simply does nothing).
/// </para>
/// </summary>
public sealed class FanChannel
{
    public required int Channel { get; init; }
    public required string Header { get; init; }
    public string? RpmSensorName { get; init; }
    public bool Controllable { get; set; } = true;
    public string? Notes { get; set; }
}

/// <summary>Board-specific wiring: which channel drives which header, and which sensor observes it.</summary>
public sealed class BoardProfile
{
    public required string BoardName { get; init; }
    public List<FanChannel> Channels { get; init; } = [];

    public IEnumerable<FanChannel> Controllable => Channels.Where(c => c.Controllable);

    /// <summary>The known Tyan S8030 layout, as measured on this machine.</summary>
    public static BoardProfile TyanS8030() => new()
    {
        BoardName = "TYAN S8030GM2NE",
        Channels =
        [
            new() { Channel = 0, Header = "CPU_FAN", RpmSensorName = "CPU_FAN" },
            new() { Channel = 1, Header = "CPU1_FAN", RpmSensorName = null },
            new() { Channel = 2, Header = "SYS_FAN_1", RpmSensorName = "SYS_FAN_1" },
            new() { Channel = 3, Header = "SYS_FAN_2", RpmSensorName = "SYS_FAN_2" },
            new() { Channel = 4, Header = "SYS_FAN_3", RpmSensorName = "SYS_FAN_3" },
            new() { Channel = 5, Header = "SYS_FAN_4", RpmSensorName = "SYS_FAN_4" },
        ],
    };
}
