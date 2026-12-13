using System.Text.Json;
using System.Text.Json.Serialization;
using FanControl.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace FanControl.Service.Tests;

/// <summary>
/// Settings persistence. Checked on a temporary directory so as not to touch
/// the real <c>%ProgramData%\FanControl</c> and not depend on process rights.
/// </summary>
public sealed class SettingsStoreTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _directory;

    public SettingsStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "fancontrol-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_directory);
    }

    private SettingsStore CreateStore() => new(NullLogger<SettingsStore>.Instance, _directory);

    /// <summary>Copy through serialization — the same way settings arrive from the API.</summary>
    private static FanControlSettings Clone(FanControlSettings settings) =>
        JsonSerializer.Deserialize<FanControlSettings>(JsonSerializer.Serialize(settings, JsonOptions), JsonOptions)!;

    [Fact]
    public void CreatesDefaultsWhenFileMissing()
    {
        var store = CreateStore();

        Assert.True(File.Exists(store.SettingsPath));
        Assert.Equal(6, store.Current.Fans.Count);
        Assert.All(store.Current.Fans, fan => Assert.False(fan.IsAuto));
    }

    [Fact]
    public void SavesAndReloadsAutoConfiguration()
    {
        var store = CreateStore();

        var updated = Clone(store.Current);
        var cpu = updated.Fans.Single(f => f.Channel == 0);
        cpu.Mode = FanMode.Auto;
        cpu.MinPercent = 30;
        cpu.Sources = [new TemperatureSource { SensorName = "CPU_Tctl_Value", ThresholdC = 72, BandC = 0 }];

        store.Replace(updated);

        // A new instance reads the file from scratch — as after a service restart.
        var reloaded = CreateStore();
        var fan = reloaded.Current.Fans.Single(f => f.Channel == 0);

        Assert.True(fan.IsAuto);
        Assert.Equal(30, fan.MinPercent);
        var source = Assert.Single(fan.Sources);
        Assert.Equal("CPU_Tctl_Value", source.SensorName);
        Assert.Equal(72, source.ThresholdC);
    }

    [Fact]
    public void InvalidSettingsAreRejectedAndPreviousOnesSurvive()
    {
        var store = CreateStore();
        var before = File.ReadAllText(store.SettingsPath);

        var broken = Clone(store.Current);
        broken.Fans[0].ManualPercent = 150;

        Assert.ThrowsAny<ArgumentException>(() => store.Replace(broken));

        Assert.Equal(before, File.ReadAllText(store.SettingsPath));
        Assert.NotEqual(150, store.Current.Fans[0].ManualPercent);
    }

    [Fact]
    public void BrokenJsonIsBackedUpAndDefaultsApplied()
    {
        File.WriteAllText(Path.Combine(_directory, "settings.json"), "{ this is not json ");

        var store = CreateStore();

        Assert.Equal(6, store.Current.Fans.Count);
        Assert.NotEmpty(System.IO.Directory.GetFiles(_directory, "settings.json.bad-*"));
    }

    [Fact]
    public void UiNodeSurvivesRoundTrip()
    {
        var store = CreateStore();

        var updated = Clone(store.Current);
        updated.Ui = new System.Text.Json.Nodes.JsonObject
        {
            ["theme"] = "dark",
            ["selectedSensors"] = new System.Text.Json.Nodes.JsonArray("CPU_Tctl_Value", "MB_Air_Inlet"),
        };

        store.Replace(updated);

        var reloaded = CreateStore();
        Assert.Equal("dark", reloaded.Current.Ui["theme"]?.GetValue<string>());
        Assert.Equal(2, reloaded.Current.Ui["selectedSensors"]?.AsArray().Count);
    }

    [Fact]
    public void SettingsAndLogsLiveInTheSameDirectory()
    {
        var store = CreateStore();

        Assert.True(System.IO.Directory.Exists(store.LogDirectory));
        Assert.StartsWith(_directory, store.SettingsPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(_directory, store.LogDirectory, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try { System.IO.Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }
}
