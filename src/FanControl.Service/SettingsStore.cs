using System.Text.Json;
using System.Text.Json.Serialization;
using FanControl.Core;

namespace FanControl.Service;

/// <summary>
/// Хранит настройки в <c>%ProgramData%\FanControl\settings.json</c>.
/// <para>
/// Файл общий для службы, трея и веб-интерфейса, поэтому запись атомарная: при сбое
/// питания не должно остаться обрезанного JSON. Узел <c>ui</c> служба не разбирает —
/// он сохраняется как есть, чтобы фронтенд мог хранить там свои настройки.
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

        // Каталог можно подменить в тестах: иначе единственным местом проверки
        // остаётся реальный %ProgramData%, который трогать нельзя.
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

    /// <summary>Текущие настройки. Изменяются только через <see cref="Replace"/>.</summary>
    public FanControlSettings Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>Проверяет и сохраняет новые настройки. При ошибке текущие остаются нетронутыми.</summary>
    public FanControlSettings Replace(FanControlSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        lock (_gate)
        {
            Write(settings);
            _current = settings;
            _logger.LogInformation("Настройки сохранены: {Path}", SettingsPath);
            return _current;
        }
    }

    private FanControlSettings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            var defaults = FanControlSettings.CreateDefault();
            Write(defaults);
            _logger.LogInformation("Созданы настройки по умолчанию: {Path}", SettingsPath);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            var loaded = JsonSerializer.Deserialize<FanControlSettings>(json, JsonOptions);
            if (loaded is null) throw new JsonException("пустой файл");

            loaded.Validate();
            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException)
        {
            // Битый файл нельзя молча перезаписывать: сохраняем копию для разбора.
            var broken = $"{SettingsPath}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Move(SettingsPath, broken); } catch (IOException) { }

            _logger.LogError(ex, "Настройки не прочитаны, сохранена копия {Broken}, применены значения по умолчанию", broken);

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
