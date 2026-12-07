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
                    Console.Error.WriteLine($"Get SEL Info не выполнен: {infoResponse.Describe()} (0x{infoResponse.CompletionCode:X2})");
                    return 1;
                }

                Console.WriteLine($"Версия SEL        : 0x{info.Version:X2}");
                Console.WriteLine($"Записей           : {info.EntryCount}");
                Console.WriteLine($"Свободно, байт    : {info.FreeSpaceBytes}");
                Console.WriteLine($"Последняя запись  : {SelEventDecoder.FormatTimestamp(info.LastAddTimeSeconds)} (время BMC)");
                Console.WriteLine($"Последняя очистка : {SelEventDecoder.FormatTimestamp(info.LastDeleteTimeSeconds)} (время BMC)");

                var timeResponse = reader.GetSelTime();
                if (timeResponse.IsSuccess && timeResponse.Data.Length >= 4)
                {
                    var d = timeResponse.Data;
                    var bmcTime = (uint)d[0] | ((uint)d[1] << 8) | ((uint)d[2] << 16) | ((uint)d[3] << 24);
                    Console.WriteLine($"Часы BMC          : {SelEventDecoder.FormatTimestamp(bmcTime)} (локальное настенное время как эпоха UTC)");
                }

                return 0;
            }

            case "list":
            {
                var count = args.Length > 2 && int.TryParse(args[2], out var n) ? Math.Clamp(n, 1, 2000) : 20;
                var result = reader.ReadRecords(IpmiSelReader.FirstRecordId, count);

                if (!result.IsSuccess && result.Records.Count == 0)
                {
                    Console.Error.WriteLine($"Чтение SEL не выполнено: {DescribeSelCode(result.CompletionCode)} (0x{result.CompletionCode:X2})");
                    return 1;
                }

                Console.WriteLine($"{"№",5}  {"ВРЕМЯ BMC",20}  {"СЕНСОР",-22}  {"СОБЫТИЕ",-34}  ДАННЫЕ");
                Console.WriteLine(new string('-', 100));

                // Имена сенсоров и пороги — из живого снимка CIM-датчиков; один обход,
                // без циклов и таймеров. При недоступности CIM — подписи по типу и номеру.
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
                    ? $"Показаны все записи ({result.Records.Count}). Записи со «*» — эпоха неустановленных часов BMC."
                    : $"Показано {result.Records.Count} из {count}; продолжение — с записи {result.NextRecordId}. Записи со «*» — эпоха неустановленных часов BMC.");
                return 0;
            }

            default:
                Console.Error.WriteLine("Использование: FanControl.Cli sel [info|list N]");
                return 1;
        }
    }

    private static string DescribeSelCode(byte code) => code switch
    {
        0x00 => "успех",
        0xC1 => "команда не поддерживается",
        0xC5 => "неверная бронь",
        0xC7 => "неверная длина запроса",
        0xC9 => "параметр вне диапазона",
        0xCB => "запись не найдена",
        _ => "отказ BMC",
    };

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
              sel [info|list N]  журнал событий BMC (SEL): сводка или список записей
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
