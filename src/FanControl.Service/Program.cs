using System.Text.Json.Serialization;
using FanControl.Core;
using FanControl.Ipmi;
using FanControl.Service;
using Microsoft.Extensions.Hosting.WindowsServices;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // Under the SCM the working directory is C:\Windows\System32, so the content root
    // has to follow the executable or wwwroot and appsettings.json are never found.
    ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
});

builder.Host.UseWindowsService();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Loopback only: this is a local administration surface, not a network service.
builder.WebHost.UseUrls("http://127.0.0.1:5080");

builder.Services.AddSingleton<IpmiAccessor>();
builder.Services.AddSingleton<CimSensorSource>();
builder.Services.AddSingleton(BoardProfile.TyanS8030());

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

app.MapGet("/api/sensors", (CimSensorSource source) =>
{
    try
    {
        return Results.Ok(source.Read());
    }
    catch (Exception ex)
    {
        // A failed read must never surface as a 500 with no explanation: the UI needs to
        // distinguish "sensors are broken" from "nothing to show".
        return Results.Problem(detail: ex.Message, title: "Не удалось прочитать датчики BMC", statusCode: 503);
    }
});

app.MapGet("/api/profile", (BoardProfile profile) => new BoardProfileDto(
    profile.BoardName,
    profile.Channels.Select(c => new FanChannelDto(c.Channel, c.Header, c.Controllable, c.RpmSensorName, c.Notes)).ToList()));

app.MapPost("/api/fans/{channel:int}", (int channel, int? duty, IpmiAccessor ipmi) =>
{
    if (duty is null) return Results.BadRequest("Параметр duty обязателен (0..100).");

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

app.MapPost("/api/fans/all", (int? duty, IpmiAccessor ipmi, BoardProfile profile) =>
{
    if (duty is null) return Results.BadRequest("Параметр duty обязателен (0..100).");

    var transport = ipmi.TryGetTransport();
    if (transport is null) return Results.Problem(detail: ipmi.Error, title: "IPMI недоступен", statusCode: 503);

    var actuator = new OemFanActuator(transport);
    var results = profile.Controllable
        .Select(c =>
        {
            var r = actuator.SetDuty(c.Channel, duty.Value);
            return new FanWriteResultDto(r.Channel, r.DutyPercent, r.CompletionCode, r.IsSuccess);
        })
        .ToList();

    return Results.Ok(results);
});

app.MapFallbackToFile("index.html");

app.Logger.LogInformation("FanControl Service запущен: {Urls}", "http://127.0.0.1:5080");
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
