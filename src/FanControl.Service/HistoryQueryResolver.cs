using System.Globalization;
using System.Text.RegularExpressions;

namespace FanControl.Service;

/// <summary>Разобранный и проклампованный запрос истории.</summary>
/// <param name="From">Начало окна (включительно).</param>
/// <param name="To">Конец окна (включительно).</param>
/// <param name="IntervalSeconds">Шаг агрегации ответа, не ниже сырого разрешения (10 с).</param>
public sealed record HistoryQuery(DateTimeOffset From, DateTimeOffset To, int IntervalSeconds);

/// <summary>
/// Разбор параметров <c>/api/history</c>. Чистая логика: тестируется без хостинга,
/// endpoint только маппит ошибку в 400.
/// <para>
/// from/to биндятся как строки и парсятся вручную: типизированный <c>DateTimeOffset?</c>
/// биндер дедуктит локальную зону, и отличить момент «без смещения» от момента
/// «со смещением» в обработчике уже нечем. Без смещения — 400, магии локальной
/// зоны не будет.
/// </para>
/// <para>
/// Проверка формата — регулярным выражением (ISO 8601 с обязательным смещением,
/// дробная секунда 1–7 знаков), затем <c>Parse</c> уже проверенной строки.
/// <c>TryParseExact</c> с roundtrip-форматом O не годится: он отклоняет
/// 3-значную дробную часть, а именно её присылает <c>Date.toISOString()</c> клиента.
/// </para>
/// </summary>
public static partial class HistoryQueryResolver
{
    public const int DefaultWindowMinutes = 60;
    public const int MinIntervalSeconds = 10;

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex IsoWithOffset();

    public static (HistoryQuery? Query, string? Error) Parse(string? from, string? to, int? interval, DateTimeOffset now)
    {
        var hasFrom = !string.IsNullOrWhiteSpace(from);
        var hasTo = !string.IsNullOrWhiteSpace(to);

        DateTimeOffset fromAt;
        DateTimeOffset toAt;

        if (!hasFrom && !hasTo)
        {
            // Дефолт под текущее окно графика: последний час.
            fromAt = now.AddMinutes(-DefaultWindowMinutes);
            toAt = now;
        }
        else if (hasFrom && !hasTo)
        {
            if (!TryParseTimestamp(from, out fromAt)) return (null, SampleError("from"));
            toAt = now; // from без to: окно до текущего момента
        }
        else if (!hasFrom && hasTo)
        {
            if (!TryParseTimestamp(to, out toAt)) return (null, SampleError("to"));
            fromAt = toAt.AddMinutes(-DefaultWindowMinutes);
        }
        else
        {
            if (!TryParseTimestamp(from, out fromAt)) return (null, SampleError("from"));
            if (!TryParseTimestamp(to, out toAt)) return (null, SampleError("to"));
        }

        if (toAt < fromAt)
            return (null, "Параметр to раньше from.");

        // Сырое разрешение истории — 10 с: клампы, а не 400.
        var intervalSeconds = interval is null or < MinIntervalSeconds ? MinIntervalSeconds : interval.Value;
        return (new HistoryQuery(fromAt, toAt, intervalSeconds), null);
    }

    private static string SampleError(string parameter) =>
        $"Параметр {parameter} не разобран: ожидается ISO 8601 со смещением, пример: 2026-12-06T18:00:00+05:00.";

    /// <summary>
    /// Строгий разбор момента: ISO 8601 с обязательным смещением (<c>Z</c> или
    /// <c>±hh:mm</c>), дробная секунда 1–7 знаков. Используется и параметрами
    /// запроса, и чтением CSV (там формат всегда без дробной части).
    /// </summary>
    public static bool TryParseTimestamp(string? value, out DateTimeOffset result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var text = value.Trim();
        if (!IsoWithOffset().IsMatch(text)) return false;

        try
        {
            // Regex пропускает форму, но не значения (месяц 13, день 45): Parse бросит —
            // это тоже отказ разбора, а не 500.
            result = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.None);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}