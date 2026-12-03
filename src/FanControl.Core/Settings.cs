using System.Text.Json.Nodes;

namespace FanControl.Core;

public enum FanMode
{
    /// <summary>Служба каналом не управляет; скважность задаётся вручную.</summary>
    Manual = 0,

    /// <summary>Скважность считается по источникам температуры.</summary>
    Auto = 1,
}

/// <summary>
/// Результат проверки канала: реагирует ли вентилятор на изменение скважности.
/// <para>
/// Нужен потому, что плата не умеет сообщать, что на разъёме: 3-контактный вентилятор
/// крутится от напряжения и на ШИМ не реагирует, а интерфейс без этой проверки честно
/// предлагает им управлять.
/// </para>
/// </summary>
public enum FanCapability
{
    Unknown = 0,
    Controllable = 1,
    NotControllable = 2,
    NoFan = 3,
}

/// <summary>
/// Настройки одного вентилятора в файле конфигурации.
/// <para>
/// Режим не переключается отдельным флагом: наличие источников температуры и есть
/// признак авторегулирования. Так невозможно получить «авто без источников» или
/// «ручной режим, который служба всё равно перезапишет».
/// </para>
/// </summary>
public sealed class FanConfig
{
    public int Channel { get; set; }
    public string Header { get; set; } = string.Empty;

    public FanMode Mode { get; set; } = FanMode.Manual;

    /// <summary>Скважность в ручном режиме.</summary>
    public int ManualPercent { get; set; } = 50;

    public int MinPercent { get; set; } = 25;
    public double RampUpPercentPerSecond { get; set; } = 1.7;
    public double RampDownPercentPerSecond { get; set; } = 0.85;
    public double CriticalC { get; set; } = 95;

    public List<TemperatureSource> Sources { get; set; } = [];

    /// <summary>Заполняется проверкой канала; по умолчанию неизвестно.</summary>
    public FanCapability Capability { get; set; } = FanCapability.Unknown;

    /// <summary>Вентилятор регулируется автоматически, и ручная запись для него запрещена.</summary>
    public bool IsAuto => Mode == FanMode.Auto && Sources.Count > 0;

    public FanSettings ToFanSettings() => new()
    {
        Channel = Channel,
        Header = Header,
        MinPercent = MinPercent,
        RampUpPercentPerSecond = RampUpPercentPerSecond,
        RampDownPercentPerSecond = RampDownPercentPerSecond,
        CriticalC = CriticalC,
        Sources = Sources,
    };
}

/// <summary>Содержимое файла настроек.</summary>
public sealed class FanControlSettings
{
    /// <summary>Период цикла регулирования, секунды.</summary>
    public int PeriodSeconds { get; set; } = 2;

    public List<FanConfig> Fans { get; set; } = [];

    /// <summary>
    /// Зарезервировано под настройки веб-интерфейса. Служба хранит этот узел как есть
    /// и не интерпретирует его: фронтенд может складывать сюда что угодно, не меняя схему.
    /// </summary>
    public JsonObject Ui { get; set; } = [];

    /// <summary>Заводские настройки: все каналы ручные, пока пользователь не настроит авто.</summary>
    public static FanControlSettings CreateDefault() => new()
    {
        PeriodSeconds = 2,
        Fans = BoardProfile.TyanS8030().Channels
            .Select(c => new FanConfig
            {
                Channel = c.Channel,
                Header = c.Header,
                Mode = FanMode.Manual,
                ManualPercent = 100,
                MinPercent = 25,
            })
            .ToList(),
        Ui = [],
    };

    public void Validate()
    {
        if (PeriodSeconds is < 1 or > 60)
            throw new ArgumentOutOfRangeException(nameof(PeriodSeconds), PeriodSeconds, "Период должен быть 1..60 с");

        var seen = new HashSet<int>();
        foreach (var fan in Fans)
        {
            if (!seen.Add(fan.Channel))
                throw new ArgumentException($"Канал {fan.Channel} указан дважды", nameof(Fans));

            if (fan.ManualPercent is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(Fans), $"Скважность канала {fan.Channel} должна быть 0..100");

            // Проверка доменных правил выполняется тем же кодом, что и в цикле.
            if (fan.IsAuto) fan.ToFanSettings().Validate();
        }
    }
}
