using System.Text.Json;
using System.Text.Json.Serialization;
using FanControl.Core;

namespace FanControl.Service;

/// <summary>
/// Stores settings in <c>%ProgramData%\FanControl\settings.json</c>.
/// <para>
/// The file is shared by the service, the tray, and the web interface, so writes are atomic:
/// a power failure must not leave truncated JSON behind. The <c>ui</c> node is not parsed by
/// the service — it is preserved as is, so the frontend can store its settings there.
/// </para>
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly ILogger<SettingsStore> _logger;
    private readonly Lock _gate = new();
    private FanControlSettings _current;

    public SettingsStore(ILogger<SettingsStore> logger, string? baseDirectory = null)
    {
        _logger = logger;

        // The directory can be substituted in tests: otherwise the only place to verify
        // remains the real %ProgramData%, which must not be touched.
        Directory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "FanControl");
        SettingsPath = Path.Combine(Directory, "settings.json");
        LogDirectory = Path.Combine(Directory, "logs");

        System.IO.Directory.CreateDirectory(Directory);
        System.IO.Directory.CreateDirectory(LogDirectory);

        _current = Load();
    }

    public string Directory { get; }

    public string SettingsPath { get; }

    public string LogDirectory { get; }

    /// <summary>Current settings. Changed only through <see cref="Replace"/>.</summary>
    public FanControlSettings Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>Validates and saves new settings. On error the current ones remain untouched.</summary>
    public FanControlSettings Replace(FanControlSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        lock (_gate)
        {
            Write(settings);
            _current = settings;
            _logger.LogInformation("Settings saved: {Path}", SettingsPath);
            return _current;
        }
    }

    private FanControlSettings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            var defaults = FanControlSettings.CreateDefault();
            Write(defaults);
            _logger.LogInformation("Default settings created: {Path}", SettingsPath);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            var loaded = JsonSerializer.Deserialize<FanControlSettings>(json, JsonOptions);
            if (loaded is null) throw new JsonException("empty file");

            loaded.Validate();
            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException)
        {
            // A broken file must not be silently overwritten: keep a copy for analysis.
            var broken = $"{SettingsPath}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Move(SettingsPath, broken); } catch (IOException) { }

            _logger.LogError(ex, "Settings not read, copy {Broken} saved, default values applied", broken);

            var defaults = FanControlSettings.CreateDefault();
            Write(defaults);
            return defaults;
        }
    }

    private void Write(FanControlSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var temp = SettingsPath + ".tmp";

        File.WriteAllText(temp, json);
        File.Move(temp, SettingsPath, overwrite: true);
    }
}
