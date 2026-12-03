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
                "set" => Set(args),
                "all" => SetAll(args),
                "help" or "-h" or "--help" => Help(),
                var other => Unknown(other),
            };
        }
        catch (IpmiUnavailableException ex)
        {
            Console.Error.WriteLine($"IPMI недоступен: {ex.Message}");
            return 3;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Ошибка: {ex.Message}");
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
            Console.Error.WriteLine($"Get Device ID не выполнен: {response.Describe()} (0x{response.CompletionCode:X2})");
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
            Console.Error.WriteLine("Датчики не получены. Нужны права администратора, иначе CIM-провайдер IPMI пуст.");
            return 1;
        }

        var selected = filter switch
        {
            "temp" => readings.Where(r => r.Kind == SensorKind.Temperature),
            "fan" => readings.Where(r => r.Kind == SensorKind.Rpm),
            _ => readings,
        };

        Console.WriteLine($"{"ДАТЧИК",-32} {"ЗНАЧЕНИЕ",12}  {"ЕД",-4} {"КРИТ",-10} №");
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
            Console.Error.WriteLine("Использование: FanControl.Cli set <канал 0..5> <скважность 0..100>");
            return 1;
        }

        using var transport = new WmiIpmiTransport();
        var actuator = new OemFanActuator(transport);
        var result = actuator.SetDuty(channel, duty);

        Console.WriteLine($"канал {result.Channel} -> {result.DutyPercent}%  CC=0x{result.CompletionCode:X2}  {Describe(result)}");
        return result.IsSuccess ? 0 : 1;
    }

    private static int SetAll(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out var duty))
        {
            Console.Error.WriteLine("Использование: FanControl.Cli all <скважность 0..100>");
            return 1;
        }

        var profile = BoardProfile.TyanS8030();
        using var transport = new WmiIpmiTransport();
        var actuator = new OemFanActuator(transport);

        foreach (var channel in profile.Channels)
        {
            var result = actuator.SetDuty(channel.Channel, duty);
            Console.WriteLine($"{channel.Header,-12} канал {channel.Channel} -> {duty,3}%  CC=0x{result.CompletionCode:X2}  {Describe(result)}");
        }

        return 0;
    }

    private static string Describe(FanWriteResult result) => result.CompletionCode switch
    {
        0x00 => "принято",
        0xC7 => "неверная длина запроса",
        0xC9 => "параметр вне диапазона",
        0xCC => "неверное поле запроса (канал/значение)",
        0xC1 => "команда не поддерживается",
        _ => "отказ BMC",
    };

    private static int Help()
    {
        Console.WriteLine("""
            FanControl CLI - диагностика каналов вентиляторов TYAN S8030

              devid              сведения о BMC (прошивка, версия IPMI, число записей SDR)
              sensors [temp|fan] показания датчиков (по умолчанию все)
              set <ch> <pct>     задать скважность на канале 0..5
              all <pct>          задать скважность на всех каналах профиля

            Требуются права администратора.
            Помните: на этой прошивке нет режима "авто" - вернуть управление BMC нельзя.
            """);
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Неизвестная команда: {command}");
        Help();
        return 1;
    }
}
