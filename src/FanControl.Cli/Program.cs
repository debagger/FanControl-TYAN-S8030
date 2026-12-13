using System.Globalization;
using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Cli;

/// <summary>
/// Diagnostic CLI. It exists so the IPMI layer can be exercised without the service,
/// and so the same code paths can be used from a console during commissioning.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return (args.Length == 0 ? "help" : args[0].ToLowerInvariant()) switch
            {
                "devid" => DeviceId(),
                "sensors" => Sensors(args),
                "sel" => Sel(args),
                "set" => Set(args),
                "all" => SetAll(args),
                "help" or "-h" or "--help" => Help(),
                var other => Unknown(other),
            };
        }
        catch (IpmiUnavailableException ex)
        {
            Console.Error.WriteLine($"IPMI unavailable: {ex.Message}");
            return 3;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 2;
        }
    }

    private static int DeviceId()
    {
        using var transport = new WmiIpmiTransport();
        var response = IpmiCommands.GetDeviceId(transport);
        var id = IpmiCommands.ParseDeviceId(response);

        if (id is null)
        {
            Console.Error.WriteLine($"Get Device ID failed: {response.Describe()} (0x{response.CompletionCode:X2})");
            return 1;
        }

        Console.WriteLine($"BMC device id     : 0x{id.DeviceId:X2}");
        Console.WriteLine($"BMC device revision: 0x{id.DeviceRevision:X2}");
        Console.WriteLine($"BMC firmware      : {id.Firmware}");
        Console.WriteLine($"IPMI version      : {id.IpmiVersion}");
        Console.WriteLine($"Manufacturer id   : {id.ManufacturerId}");
        Console.WriteLine($"Product id        : 0x{id.ProductId:X4}");

        var sdr = IpmiCommands.GetSdrRepositoryInfo(transport);
        if (sdr.IsSuccess && sdr.Data.Length >= 11)
        {
            var count = sdr.Data[6] | (sdr.Data[7] << 8);
            Console.WriteLine($"SDR records       : {count}");
        }

        return 0;
    }

    private static int Sensors(string[] args)
    {
        var filter = args.Length > 1 ? args[1].ToLowerInvariant() : "all";

        var source = new CimSensorSource();
        var readings = source.Read();

        if (readings.Count == 0)
        {
            Console.Error.WriteLine("No sensors read. Administrator rights are required, otherwise the IPMI CIM provider is empty.");
            return 1;
        }

        var selected = filter switch
        {
            "temp" => readings.Where(r => r.Kind == SensorKind.Temperature),
            "fan" => readings.Where(r => r.Kind == SensorKind.Rpm),
            _ => readings,
        };

        Console.WriteLine($"{"SENSOR",-32} {"VALUE",12}  {"UNIT",-4} {"CRIT",-10} No");
        Console.WriteLine(new string('-', 78));

        foreach (var reading in selected.OrderBy(r => r.Kind).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            var critical = reading.CriticalHigh is { } high ? $"<{high:0.#}" : string.Empty;
            var number = reading.SensorNumber is { } n ? $"0x{n:X2}" : string.Empty;
            Console.WriteLine($"{reading.Name,-32} {reading.Value,12:0.##}  {reading.Unit,-4} {critical,-10} {number}");
        }

        return 0;
    }

    private static int Set(string[] args)
    {
        if (args.Length < 3 || !int.TryParse(args[1], out var channel) || !int.TryParse(args[2], out var duty))
        {
            Console.Error.WriteLine("Usage: FanControl.Cli set <channel 0..5> <duty 0..100>");
            return 1;
        }

        using var transport = new WmiIpmiTransport();
        var actuator = new OemFanActuator(transport);
        var result = actuator.SetDuty(channel, duty);

        Console.WriteLine($"channel {result.Channel} -> {result.DutyPercent}%  CC=0x{result.CompletionCode:X2}  {Describe(result)}");
        return result.IsSuccess ? 0 : 1;
    }

    private static int SetAll(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out var duty))
        {
            Console.Error.WriteLine("Usage: FanControl.Cli all <duty 0..100>");
            return 1;
        }

        var profile = BoardProfile.TyanS8030();
        using var transport = new WmiIpmiTransport();
        var actuator = new OemFanActuator(transport);

        foreach (var channel in profile.Channels)
        {
            var result = actuator.SetDuty(channel.Channel, duty);
            Console.WriteLine($"{channel.Header,-12} channel {channel.Channel} -> {duty,3}%  CC=0x{result.CompletionCode:X2}  {Describe(result)}");
        }

        return 0;
    }

    private static int Sel(string[] args)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "info";

        using var transport = new WmiIpmiTransport();
        var reader = new IpmiSelReader(transport);

        switch (sub)
        {
            case "info":
            {
                var infoResponse = reader.GetSelInfo();
                var info = SelInfo.Parse(infoResponse);
                if (info is null)
                {
                    Console.Error.WriteLine($"Get SEL Info failed: {infoResponse.Describe()} (0x{infoResponse.CompletionCode:X2})");
                    return 1;
                }

                Console.WriteLine($"SEL version       : 0x{info.Version:X2}");
                Console.WriteLine($"Records           : {info.EntryCount}");
                Console.WriteLine($"Free space, bytes : {info.FreeSpaceBytes}");
                Console.WriteLine($"Last record       : {SelEventDecoder.FormatTimestamp(info.LastAddTimeSeconds)} (BMC time)");
                Console.WriteLine($"Last clear        : {SelEventDecoder.FormatTimestamp(info.LastDeleteTimeSeconds)} (BMC time)");

                var timeResponse = reader.GetSelTime();
                if (timeResponse.IsSuccess && timeResponse.Data.Length >= 4)
                {
                    var d = timeResponse.Data;
                    var bmcTime = (uint)d[0] | ((uint)d[1] << 8) | ((uint)d[2] << 16) | ((uint)d[3] << 24);
                    Console.WriteLine($"BMC clock         : {SelEventDecoder.FormatTimestamp(bmcTime)} (local wall-clock time as UTC epoch)");
                }

                return 0;
            }

            case "list":
            {
                var count = args.Length > 2 && int.TryParse(args[2], out var n) ? Math.Clamp(n, 1, 2000) : 20;
                var result = reader.ReadRecords(IpmiSelReader.FirstRecordId, count);

                if (!result.IsSuccess && result.Records.Count == 0)
                {
                    Console.Error.WriteLine($"SEL read failed: {DescribeSelCode(result.CompletionCode)} (0x{result.CompletionCode:X2})");
                    return 1;
                }

                Console.WriteLine($"{"No",5}  {"BMC TIME",20}  {"SENSOR",-22}  {"EVENT",-34}  DATA");
                Console.WriteLine(new string('-', 100));

                // Sensor names and thresholds come from a live snapshot of CIM sensors; one pass,
                // no loops and no timers. When CIM is unavailable — labels by type and number.
                IReadOnlyDictionary<int, SensorReading> readings = new Dictionary<int, SensorReading>();
                try
                {
                    readings = new CimSensorSource().Read()
                        .Where(r => r.SensorNumber is not null)
                        .GroupBy(r => r.SensorNumber!.Value)
                        .ToDictionary(g => g.Key, g => g.First());
                }
                catch (IpmiUnavailableException)
                {
                }

                foreach (var record in result.Records)
                {
                    readings.TryGetValue(record.SensorNumber, out var reading);
                    var clockMark = SelEventDecoder.IsClockNotSet(record.TimestampSeconds) ? "*" : " ";
                    var time = SelEventDecoder.FormatTimestamp(record.TimestampSeconds) + clockMark;
                    Console.WriteLine($"{record.RecordId,5}  {time,20}  {SelEventDecoder.SensorName(record, reading),-22}  {SelEventDecoder.EventDescription(record, reading),-34}  {record.RawEventData}");
                }

                Console.WriteLine(result.AtEnd
                    ? $"All records shown ({result.Records.Count}). Records with \"*\" are from the era of unset BMC clocks."
                    : $"Shown {result.Records.Count} of {count}; continuation starts at record {result.NextRecordId}. Records with \"*\" are from the era of unset BMC clocks.");
                return 0;
            }

            default:
                Console.Error.WriteLine("Usage: FanControl.Cli sel [info|list N]");
                return 1;
        }
    }

    private static string DescribeSelCode(byte code) => code switch
    {
        0x00 => "success",
        0xC1 => "command not supported",
        0xC5 => "invalid reservation",
        0xC7 => "invalid request length",
        0xC9 => "parameter out of range",
        0xCB => "record not found",
        _ => "BMC rejection",
    };

    private static string Describe(FanWriteResult result) => result.CompletionCode switch
    {
        0x00 => "accepted",
        0xC7 => "invalid request length",
        0xC9 => "parameter out of range",
        0xCC => "invalid request field (channel/value)",
        0xC1 => "command not supported",
        _ => "BMC rejection",
    };

    private static int Help()
    {
        Console.WriteLine("""
            FanControl CLI - TYAN S8030 fan channel diagnostics

              devid              BMC info (firmware, IPMI version, SDR record count)
              sensors [temp|fan] sensor readings (all by default)
              sel [info|list N]  BMC event log (SEL): summary or record list
              set <ch> <pct>     set duty on channel 0..5
              all <pct>          set duty on all profile channels

            Administrator rights are required.
            Remember: this firmware has no "auto" mode - control cannot be returned to the BMC.
            """);
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        Help();
        return 1;
    }
}
