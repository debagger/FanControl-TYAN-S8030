using FanControl.Core;

namespace FanControl.Ipmi;

/// <summary>
/// Tyan/AMI OEM fan control: NetFn 0x2E, Command 0x44, payload <c>FD 19 00 &lt;channel&gt; 01 &lt;duty&gt;</c>.
/// <para>
/// The payload length is exactly six bytes. This was verified against the live BMC: four,
/// five and seven byte payloads are rejected with 0xC7 ("request data length invalid"),
/// while six bytes reach the parameter check and return 0xCC for an out-of-range channel.
/// </para>
/// <para>
/// There is no "automatic" mode on this firmware - duty 0xFF is rejected with 0xCC. The
/// firmware therefore never takes the fans back on its own, which is why callers must treat
/// "stop controlling" as "drive to a safe duty", never as "release".
/// </para>
/// </summary>
public sealed class OemFanActuator(IIpmiTransport transport) : IFanActuator
{
    public const byte OemNetFunction = 0x2E;
    public const byte OemSetDutyCommand = 0x44;

    private static readonly byte[] Magic = [0xFD, 0x19, 0x00];

    /// <summary>Channels 0..5 exist on the S8030 (CPU_FAN, CPU1_FAN, SYS_FAN_1..4).</summary>
    public const int HighestChannel = 5;

    public string Name => "TYAN OEM 0x2E/0x44";

    public int MaxChannel => HighestChannel;

    public FanWriteResult SetDuty(int channel, int dutyPercent)
    {
        if (channel is < 0 or > HighestChannel)
            throw new ArgumentOutOfRangeException(nameof(channel), channel, $"Допустимые каналы: 0..{HighestChannel}");

        if (dutyPercent is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(dutyPercent), dutyPercent, "Скважность должна быть 0..100");

        var payload = new byte[6];
        Magic.CopyTo(payload, 0);
        payload[3] = (byte)channel;
        payload[4] = 0x01;
        payload[5] = (byte)dutyPercent;

        var response = transport.Send(OemNetFunction, OemSetDutyCommand, payload);
        return new FanWriteResult(channel, dutyPercent, response.CompletionCode);
    }

    public IReadOnlyList<FanWriteResult> SetAll(int dutyPercent, IEnumerable<int> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        var results = new List<FanWriteResult>();
        foreach (var channel in channels)
        {
            results.Add(SetDuty(channel, dutyPercent));
        }

        return results;
    }
}

/// <summary>Convenience reader for standard IPMI commands we rely on.</summary>
public static class IpmiCommands
{
    /// <summary>Get Device ID (NetFn 0x06 / Cmd 0x01).</summary>
    public static IpmiResponse GetDeviceId(IIpmiTransport transport) => transport.Send(0x06, 0x01);

    /// <summary>Get Sensor Reading (NetFn 0x04 / Cmd 0x2D) for one sensor number.</summary>
    public static IpmiResponse GetSensorReading(IIpmiTransport transport, byte sensorNumber) =>
        transport.Send(0x04, 0x2D, [sensorNumber]);

    /// <summary>Get SDR Repository Info (NetFn 0x0A / Cmd 0x20).</summary>
    public static IpmiResponse GetSdrRepositoryInfo(IIpmiTransport transport) => transport.Send(0x0A, 0x20);

    /// <summary>
    /// Read one SDR record. <b>Not</b> the standard 0x21: this firmware answers 0x21 with 0xC7
    /// and serves SDR through 0x23 instead.
    /// </summary>
    public static IpmiResponse GetSdrRecord(IIpmiTransport transport, ushort recordId, byte offset = 0, byte bytesToRead = 0xFF) =>
        transport.Send(0x0A, 0x23,
        [
            0x00, 0x00,
            (byte)(recordId & 0xFF), (byte)(recordId >> 8),
            offset, bytesToRead,
        ]);

    /// <summary>Decoded Get Device ID reply.</summary>
    public sealed record BmcDeviceId(
        byte DeviceId,
        byte DeviceRevision,
        byte FirmwareMajor,
        byte FirmwareMinor,
        byte IpmiVersionByte,
        string ManufacturerId,
        ushort ProductId)
    {
        public string Firmware => $"{FirmwareMajor}.{FirmwareMinor:00}";
        public string IpmiVersion => $"{IpmiVersionByte & 0x0F}.{IpmiVersionByte >> 4}";
    }

    public static BmcDeviceId? ParseDeviceId(IpmiResponse response)
    {
        if (!response.IsSuccess || response.Data.Length < 13) return null;

        var d = response.Data;
        var manufacturer = (uint)(d[6] | (d[7] << 8) | (d[8] << 16));

        return new BmcDeviceId(
            DeviceId: d[0],
            DeviceRevision: d[1],
            FirmwareMajor: d[2],
            FirmwareMinor: d[3],
            IpmiVersionByte: d[4],
            ManufacturerId: $"0x{manufacturer:X6}",
            ProductId: (ushort)(d[9] | (d[10] << 8)));
    }
}
