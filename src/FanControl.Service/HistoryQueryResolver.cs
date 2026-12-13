using System.Globalization;
using System.Text.RegularExpressions;

namespace FanControl.Service;

/// <summary>Parsed and clamped history query.</summary>
/// <param name="From">Window start (inclusive).</param>
/// <param name="To">Window end (inclusive).</param>
/// <param name="IntervalSeconds">Response aggregation step, not below the raw resolution (10 s).</param>
public sealed record HistoryQuery(DateTimeOffset From, DateTimeOffset To, int IntervalSeconds);

/// <summary>
/// Parsing of <c>/api/history</c> parameters. Pure logic: tested without hosting,
/// the endpoint only maps the error to 400.
/// <para>
/// from/to are bound as strings and parsed manually: a typed <c>DateTimeOffset?</c>
/// binder deduces the local zone, and telling a moment "without offset" from a moment
/// "with offset" is no longer possible in the handler. No offset — 400; no local-zone
/// magic.
/// </para>
/// <para>
/// Format check — a regular expression (ISO 8601 with a required offset,
/// fractional second 1–7 digits), then <c>Parse</c> of the already-validated string.
/// <c>TryParseExact</c> with the roundtrip format O does not work: it rejects
/// the 3-digit fractional part, which is exactly what the client's <c>Date.toISOString()</c> sends.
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
            // Default for the current chart window: the last hour.
            fromAt = now.AddMinutes(-DefaultWindowMinutes);
            toAt = now;
        }
        else if (hasFrom && !hasTo)
        {
            if (!TryParseTimestamp(from, out fromAt)) return (null, SampleError("from"));
            toAt = now; // from without to: window up to the current moment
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
            return (null, "Parameter to is earlier than from.");

        // Raw history resolution is 10 s: clamping, not 400.
        var intervalSeconds = interval is null or < MinIntervalSeconds ? MinIntervalSeconds : interval.Value;
        return (new HistoryQuery(fromAt, toAt, intervalSeconds), null);
    }

    private static string SampleError(string parameter) =>
        $"Parameter {parameter} could not be parsed: ISO 8601 with offset is expected, example: 2026-12-06T18:00:00+05:00.";

    /// <summary>
    /// Strict timestamp parsing: ISO 8601 with a required offset (<c>Z</c> or
    /// <c>±hh:mm</c>), fractional second 1–7 digits. Used both by request parameters
    /// and by CSV reading (there the format is always without a fractional part).
    /// </summary>
    public static bool TryParseTimestamp(string? value, out DateTimeOffset result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var text = value.Trim();
        if (!IsoWithOffset().IsMatch(text)) return false;

        try
        {
            // The regex passes the shape but not the values (month 13, day 45): Parse throws —
            // this is also a parse rejection, not a 500.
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