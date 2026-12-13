using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>
/// The single BMC poller with a shared snapshot.
/// <para>
/// Enumerating <c>CIM_NumericSensor</c> forces the CIM provider to re-poll
/// all BMC sensors and takes seconds. If every HTTP request did this itself, requests
/// would overlap and stop completing. Therefore only the regulation loop reads,
/// and the API serves the last snapshot.
/// </para>
/// </summary>
public sealed class SensorSampler(CimSensorSource source, SensorHistoryStore history, ILogger<SensorSampler> logger)
{
    private readonly Lock _gate = new();
    private IReadOnlyList<SensorReading> _last = [];
    private DateTimeOffset _sampledAt = DateTimeOffset.MinValue;

    public DateTimeOffset SampledAt
    {
        get { lock (_gate) return _sampledAt; }
    }

    /// <summary>Force-refresh the snapshot. Used by the regulation loop.</summary>
    public IReadOnlyList<SensorReading> Refresh()
    {
        lock (_gate)
        {
            try
            {
                _last = source.Read();
            }
            catch (Exception ex)
            {
                // An empty snapshot is treated as data loss and leads to failsafe.
                logger.LogError(ex, "Failed to read BMC sensors");
                _last = [];
            }

            _sampledAt = DateTimeOffset.UtcNow;

            // History: outside the failsafe area above — a read failure must not zero the
            // snapshot and drive the fans into emergency. Record() does not throw; calling it under
            // _gate is fine because the store only has in-memory operations inside.
            history.Record(_sampledAt, _last);

            return _last;
        }
    }

    /// <summary>
    /// Return the snapshot. Refreshes it only if it is older than <paramref name="maxAge"/>,
    /// so an ordinary API request is not blocked for seconds.
    /// </summary>
    public IReadOnlyList<SensorReading> Get(TimeSpan maxAge)
    {
        lock (_gate)
        {
            if (_last.Count > 0 && DateTimeOffset.UtcNow - _sampledAt < maxAge) return _last;
        }

        return Refresh();
    }
}
