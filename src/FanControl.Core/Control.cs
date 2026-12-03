namespace FanControl.Core;

/// <summary>
/// Нормализация имён датчиков BMC.
/// <para>
/// CIM-провайдер отдаёт имена вида <c>CPU_Tctl_Value(1.0.32)</c>, где в скобках закодирован
/// адрес сенсора. В конфигурации пользователь видит осмысленное имя без скобок, поэтому
/// сравнение идёт по нормализованной форме.
/// </para>
/// </summary>
public static class SensorNaming
{
    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var paren = name.IndexOf('(');
        return (paren < 0 ? name : name[..paren]).Trim();
    }
}

/// <summary>
/// Один источник температуры для вентилятора: датчик и его верхний порог.
/// </summary>
public sealed record TemperatureSource
{
    public required string SensorName { get; init; }

    /// <summary>Порог, выше которого вентилятор начинает повышать обороты.</summary>
    public required double ThresholdC { get; init; }

    /// <summary>
    /// Ширина пропорциональной полосы выше порога, °C.
    /// <para>
    /// <c>0</c> — ступенька: превысили порог, цель 100 %. Больше нуля — цель растёт линейно
    /// от <see cref="FanSettings.MinPercent"/> до 100 % на этом интервале, что даёт устойчивые
    /// промежуточные обороты вместо предельного цикла «минимум → 100 % → минимум».
    /// </para>
    /// </summary>
    public double BandC { get; init; }
}

/// <summary>Настройки одного управляемого вентилятора.</summary>
public sealed class FanSettings
{
    public required int Channel { get; init; }
    public required string Header { get; init; }

    /// <summary>Скважность, к которой вентилятор опускается, когда все датчики ниже порогов.</summary>
    public int MinPercent { get; init; } = 25;

    /// <summary>Скорость подъёма, %/с. 1,7 %/с соответствует полному ходу за минуту.</summary>
    public double RampUpPercentPerSecond { get; init; } = 1.7;

    /// <summary>Скорость спада, %/с. Медленнее подъёма: телеметрия BMC отстаёт на 2–6 с.</summary>
    public double RampDownPercentPerSecond { get; init; } = 0.85;

    /// <summary>При этой температуре вентилятор уходит на 100 % мгновенно, минуя плавность.</summary>
    public double CriticalC { get; init; } = 95;

    public IReadOnlyList<TemperatureSource> Sources { get; init; } = [];

    public void Validate()
    {
        if (Channel < 0) throw new ArgumentOutOfRangeException(nameof(Channel), Channel, "Канал не может быть отрицательным");
        if (MinPercent is < 0 or > 99) throw new ArgumentOutOfRangeException(nameof(MinPercent), MinPercent, "Минимум должен быть 0..99");
        if (RampUpPercentPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(RampUpPercentPerSecond), "Скорость подъёма должна быть положительной");
        if (RampDownPercentPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(RampDownPercentPerSecond), "Скорость спада должна быть положительной");

        foreach (var source in Sources)
        {
            if (string.IsNullOrWhiteSpace(source.SensorName))
                throw new ArgumentException("У источника температуры должно быть имя датчика", nameof(Sources));
            if (source.BandC < 0)
                throw new ArgumentOutOfRangeException(nameof(Sources), $"Полоса датчика {source.SensorName} не может быть отрицательной");

            // Критический порог обязан быть выше рабочего, иначе защита сработает
            // раньше обычного регулирования и смысл порогов пропадёт.
            if (CriticalC <= source.ThresholdC)
                throw new ArgumentException(
                    $"Критическая температура {CriticalC} °C должна быть выше порога {source.ThresholdC} °C датчика {source.SensorName}",
                    nameof(Sources));
        }
    }
}

/// <summary>Решение регулятора по одному вентилятору за один такт.</summary>
/// <param name="DutyPercent">Фактическая скважность после ограничения скорости.</param>
/// <param name="TargetPercent">Скважность, к которой регулятор идёт (<paramref name="DutyPercent"/> догоняет её).</param>
public sealed record FanDecision(
    int DutyPercent,
    bool Failsafe,
    string Reason,
    double? HottestC,
    int TargetPercent);

/// <summary>
/// Регулятор одного вентилятора.
/// <para>
/// Цель: максимум по источникам температуры. Ниже порога — минимум; выше порога — подъём
/// к 100 % (полоса = 0) или линейный рост внутри полосы. Фактическая скважность меняется
/// не быстрее заданных скоростей, поэтому «плавно» обеспечивается ограничением скорости,
/// а не сглаживанием цели.
/// </para>
/// <para>
/// Начальная скважность по умолчанию 100 %: при старте службы фактическое состояние
/// неизвестно, и безопаснее медленно спускаться, чем мгновенно сбросить охлаждение.
/// </para>
/// </summary>
public sealed class FanController
{
    private readonly FanSettings _settings;
    private double _current;

    public FanController(FanSettings settings, double initialDutyPercent = 100)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        _settings = settings;
        _current = Math.Clamp(initialDutyPercent, settings.MinPercent, 100);
    }

    public FanSettings Settings => _settings;

    public int CurrentDuty => (int)Math.Round(_current, MidpointRounding.AwayFromZero);

    public FanDecision Update(IReadOnlyList<SensorReading> readings, TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(readings);

        // Пропавший выбранный датчик означает «не знаем, что с компонентом». Это не повод
        // считать его холодным: уходим на полные обороты.
        var missing = new List<string>();
        double? hottest = null;
        var target = _settings.MinPercent;

        foreach (var source in _settings.Sources)
        {
            var reading = FindReading(readings, source.SensorName);
            if (reading is null || !double.IsFinite(reading.Value))
            {
                missing.Add(source.SensorName);
                continue;
            }

            if (hottest is null || reading.Value > hottest) hottest = reading.Value;
            target = Math.Max(target, TargetPercent(source, reading.Value));
        }

        if (missing.Count > 0)
        {
            _current = 100;
            return new FanDecision(100, true, $"нет данных: {string.Join(", ", missing)}", hottest, 100);
        }

        if (hottest is { } critical && critical >= _settings.CriticalC)
        {
            _current = 100;
            return new FanDecision(100, true, $"критическая температура {critical:0.#} °C", hottest, 100);
        }

        var boundedTarget = Math.Clamp(target, _settings.MinPercent, 100);
        var previous = _current;
        _current = ApplySlew(previous, boundedTarget, elapsed);

        var duty = CurrentDuty;
        var reason = hottest is { } t
            ? $"{t:0.#} °C -> {duty}%"
            : $"нет источников -> {duty}%";

        return new FanDecision(duty, false, reason, hottest, boundedTarget);
    }

    /// <summary>Целевая скважность по одному источнику температуры.</summary>
    internal int TargetPercent(TemperatureSource source, double temperatureC)
    {
        if (temperatureC <= source.ThresholdC) return _settings.MinPercent;
        if (source.BandC <= 0) return 100;

        var ratio = Math.Clamp((temperatureC - source.ThresholdC) / source.BandC, 0, 1);
        return (int)Math.Round(_settings.MinPercent + ratio * (100 - _settings.MinPercent));
    }

    private double ApplySlew(double current, double target, TimeSpan elapsed)
    {
        var seconds = Math.Max(0, elapsed.TotalSeconds);

        if (target > current)
        {
            var step = _settings.RampUpPercentPerSecond * seconds;
            return Math.Min(target, current + step);
        }

        var down = _settings.RampDownPercentPerSecond * seconds;
        return Math.Max(target, current - down);
    }

    private static SensorReading? FindReading(IReadOnlyList<SensorReading> readings, string sensorName)
    {
        foreach (var reading in readings)
        {
            if (reading.Kind != SensorKind.Temperature) continue;
            if (string.Equals(SensorNaming.Normalize(reading.Name), sensorName, StringComparison.OrdinalIgnoreCase))
                return reading;
        }

        return null;
    }
}
