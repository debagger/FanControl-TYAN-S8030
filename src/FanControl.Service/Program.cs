using System.Globalization;
using System.Text.Json.Serialization;
using FanControl.Core;
using FanControl.Ipmi;
using FanControl.Service;
using Microsoft.Extensions.Hosting.WindowsServices;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // Под SCM рабочий каталог — C:\Windows\System32, поэтому корень содержимого
    // обязан следовать за exe, иначе не найдутся wwwroot и appsettings.json.
    ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
});

builder.Host.UseWindowsService();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Только петля: это локальная административная поверхность, а не сетевой сервис.
builder.WebHost.UseUrls("http://127.0.0.1:5080");

builder.Services.AddSingleton<IpmiAccessor>();
builder.Services.AddSingleton<CimSensorSource>();
builder.Services.AddSingleton<SensorSampler>();

// История показаний сенсоров. TimeProvider включён в базовый фреймворк с .NET 8,
// пакеты не нужны. Фабрика стора — у конструктора есть необязательный каталог
// (паттерн SettingsStore). Hosted-регистрация ЯВНО переиспользует singleton:
// AddHostedService<SensorHistoryStore>() зарегистрировала бы отдельный descriptor
// IHostedService -> T, и второй инстанс стора создался бы при любом порядке
// регистраций — ring-данные разъехались бы между endpoint'ом и фоновым циклом.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new SensorHistoryStore(
    sp.GetRequiredService<ILogger<SensorHistoryStore>>(),
    sp.GetRequiredService<TimeProvider>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<SensorHistoryStore>());

// Через фабрику, а не AddSingleton<T>(): у конструктора есть необязательный каталог,
// а встроенный контейнер не умеет подставлять значения по умолчанию.
builder.Services.AddSingleton(sp => new SettingsStore(sp.GetRequiredService<ILogger<SettingsStore>>()));

builder.Services.AddSingleton<RegulationRuntime>();
builder.Services.AddSingleton<ChannelProbe>();

// BoardProfile обязан быть в DI: /api/profile принимает его как параметр, а любой
// незарегистрированный сложный параметр minimal API трактует как тело запроса и
// роняет построение ВСЕЙ таблицы маршрутов — тогда 500 отвечают все эндпоинты.
builder.Services.AddSingleton(BoardProfile.TyanS8030());

builder.Services.AddHostedService<RegulationLoop>();
builder.Services.AddHostedService<StartupProbe>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/info", (IpmiAccessor ipmi) =>
{
    var board = BoardProfile.TyanS8030().BoardName;

    if (ipmi.TryGetTransport() is null)
    {
        return new BmcInfoDto(board, false, null, null, null, null, ipmi.Error);
    }

    try
    {
        using var transport = new WmiIpmiTransport();
        var response = IpmiCommands.GetDeviceId(transport);
        var id = IpmiCommands.ParseDeviceId(response);

        return id is null
            ? new BmcInfoDto(board, false, null, null, null, null, $"Get Device ID: {response.Describe()}")
            : new BmcInfoDto(board, true, id.Firmware, id.IpmiVersion, id.ManufacturerId, $"0x{id.ProductId:X4}", null);
    }
    catch (IpmiUnavailableException ex)
    {
        return new BmcInfoDto(board, false, null, null, null, null, ex.Message);
    }
});

app.MapGet("/api/sensors", (SensorSampler sampler) =>
{
    // Отдаём последний снимок: перечисление CIM-провайдера занимает секунды, и делать
    // его на каждый HTTP-запрос нельзя — параллельные запросы накладываются и висят.
    var readings = sampler.Get(TimeSpan.FromSeconds(30));

    return readings.Count == 0
        ? Results.Problem(detail: "BMC не вернул ни одного датчика", title: "Нет данных", statusCode: 503)
        : Results.Ok(readings);
});

app.MapGet("/api/history", (string? from, string? to, int? interval, string? sensors, SensorHistoryStore history) =>
{
    // from/to биндятся как строки и парсятся вручную: типизированный DateTimeOffset?
    // биндер дедуктит локальную зону, и момент «без смещения» уже не отличить.
    var (query, error) = HistoryQueryResolver.Parse(from, to, interval, DateTimeOffset.Now);
    if (query is null)
        return Results.Problem(detail: error ?? "Некорректный запрос", title: "Некорректный запрос", statusCode: 400);

    // Фильтр id применяется по реестру стора: неизвестные id игнорируются,
    // ответ остаётся 200. Пустой параметр — все известные сенсоры.
    IReadOnlyList<string>? ids = null;
    if (!string.IsNullOrWhiteSpace(sensors))
        ids = sensors.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    var result = history.Query(query.From, query.To, query.IntervalSeconds, ids);

    return Results.Ok(new HistoryResponseDto(
        query.From.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
        query.To.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
        query.IntervalSeconds,
        [.. result.Sensors.Select(s => new HistorySensorDto(s.Id, s.Name, s.Kind.ToString(), s.Unit))],
        [.. result.Series.Select(s => new HistorySeriesDto(s.Id, s.Points))]));
});

app.MapGet("/api/profile", (BoardProfile profile) => new BoardProfileDto(
    profile.BoardName,
    profile.Channels.Select(c => new FanChannelDto(c.Channel, c.Header, c.Controllable, c.RpmSensorName, c.Notes)).ToList()));

app.MapGet("/api/settings", (SettingsStore store) => Results.Ok(store.Current));

app.MapPut("/api/settings", (FanControlSettings settings, SettingsStore store) =>
{
    try
    {
        return Results.Ok(store.Replace(settings));
    }
    catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
    {
        return Results.BadRequest(ex.Message);
    }
});

app.MapGet("/api/status", (SettingsStore store, RegulationRuntime runtime) =>
{
    var settings = store.Current;
    var snapshot = runtime.Snapshot();

    var fans = settings.Fans
        .OrderBy(f => f.Channel)
        .Select(f =>
        {
            snapshot.Decisions.TryGetValue(f.Channel, out var decision);
            return new FanStatusDto(
                f.Channel,
                f.Header,
                f.IsAuto,
                decision?.DutyPercent,
                decision?.TargetPercent,
                decision?.Failsafe ?? false,
                decision?.Reason);
        })
        .ToList();

    return Results.Ok(new StatusDto(snapshot.Active, snapshot.Error, snapshot.LastTick, settings.PeriodSeconds, fans));
});

app.MapPost("/api/fans/{channel:int}", (int channel, int? duty, SettingsStore store, IpmiAccessor ipmi) =>
{
    if (duty is null) return Results.BadRequest("Параметр duty обязателен (0..100).");

    var fan = store.Current.Fans.FirstOrDefault(f => f.Channel == channel);
    if (fan is null) return Results.BadRequest($"Неизвестный канал {channel}.");

    // Авторегулирование выключает ручное управление для этого вентилятора:
    // иначе пользователь и служба перебивали бы друг друга каждые две секунды.
    if (fan.IsAuto)
    {
        return Results.BadRequest(
            $"Канал {channel} ({fan.Header}) под авторегулированием. Уберите источники температуры в настройках, чтобы управлять вручную.");
    }

    var transport = ipmi.TryGetTransport();
    if (transport is null) return Results.Problem(detail: ipmi.Error, title: "IPMI недоступен", statusCode: 503);

    try
    {
        var actuator = new OemFanActuator(transport);
        var result = actuator.SetDuty(channel, duty.Value);
        return Results.Ok(new FanWriteResultDto(result.Channel, result.DutyPercent, result.CompletionCode, result.IsSuccess));
    }
    catch (ArgumentOutOfRangeException ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

app.MapPost("/api/fans/all", (int? duty, SettingsStore store, IpmiAccessor ipmi) =>
{
    if (duty is null) return Results.BadRequest("Параметр duty обязателен (0..100).");

    var transport = ipmi.TryGetTransport();
    if (transport is null) return Results.Problem(detail: ipmi.Error, title: "IPMI недоступен", statusCode: 503);

    var actuator = new OemFanActuator(transport);
    var results = store.Current.Fans
        .Where(f => !f.IsAuto)
        .Select(f =>
        {
            var r = actuator.SetDuty(f.Channel, duty.Value);
            return new FanWriteResultDto(r.Channel, r.DutyPercent, r.CompletionCode, r.IsSuccess);
        })
        .ToList();

    return Results.Ok(results);
});

app.MapPost("/api/channels/{channel:int}/probe", async (int channel, SettingsStore store, ChannelProbe probe) =>
{
    var fan = store.Current.Fans.FirstOrDefault(f => f.Channel == channel);
    if (fan is null) return Results.BadRequest($"Неизвестный канал {channel}.");

    // В авторежиме цикл перебивал бы уставку во время проверки.
    if (fan.IsAuto)
    {
        return Results.BadRequest(
            $"Канал {channel} ({fan.Header}) под авторегулированием: переведите его в ручной режим перед проверкой.");
    }

    try
    {
        var result = await probe.RunAsync(fan, CancellationToken.None);

        fan.Capability = result.Capability;
        store.Replace(store.Current);

        return Results.Ok(new ProbeResultDto(result.Capability.ToString(), result.RpmHigh, result.RpmLow, result.Message));
    }
    catch (IpmiUnavailableException ex)
    {
        return Results.Problem(detail: ex.Message, title: "IPMI недоступен", statusCode: 503);
    }
});

app.MapFallbackToFile("index.html");

app.Logger.LogInformation("FanControl Service запущен на http://127.0.0.1:5080");
app.Run();

internal sealed record BmcInfoDto(
    string BoardName,
    bool IpmiAvailable,
    string? Firmware,
    string? IpmiVersion,
    string? ManufacturerId,
    string? ProductId,
    string? Error);

internal sealed record FanChannelDto(int Channel, string Header, bool Controllable, string? RpmSensorName, string? Notes);

internal sealed record BoardProfileDto(string BoardName, IReadOnlyList<FanChannelDto> Channels);

internal sealed record FanWriteResultDto(int Channel, int DutyPercent, byte CompletionCode, bool IsSuccess);

internal sealed record ProbeResultDto(string Capability, int? RpmHigh, int? RpmLow, string Message);

internal sealed record FanStatusDto(
    int Channel,
    string Header,
    bool Auto,
    int? DutyPercent,
    int? TargetPercent,
    bool Failsafe,
    string? Reason);

internal sealed record StatusDto(
    bool Active,
    string? Error,
    DateTimeOffset? LastTick,
    int PeriodSeconds,
    IReadOnlyList<FanStatusDto> Fans);

internal sealed record HistoryResponseDto(
    string From,
    string To,
    int IntervalSeconds,
    IReadOnlyList<HistorySensorDto> Sensors,
    IReadOnlyList<HistorySeriesDto> Series);

internal sealed record HistorySensorDto(string Id, string Name, string Kind, string Unit);

internal sealed record HistorySeriesDto(string Id, IReadOnlyList<double[]> Points);
