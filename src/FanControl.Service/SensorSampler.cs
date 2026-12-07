using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>
/// Единственный опросчик BMC с общим снимком.
/// <para>
/// Перечисление <c>CIM_NumericSensor</c> заставляет CIM-провайдер заново опрашивать
/// все датчики BMC и занимает секунды. Если каждый HTTP-запрос делает это сам, запросы
/// накладываются друг на друга и перестают завершаться. Поэтому читает только цикл
/// регулирования, а API отдаёт последний снимок.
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

    /// <summary>Принудительно обновить снимок. Используется циклом регулирования.</summary>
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
                // Пустой снимок трактуется как потеря данных и ведёт к failsafe.
                logger.LogError(ex, "Не удалось прочитать датчики BMC");
                _last = [];
            }

            _sampledAt = DateTimeOffset.UtcNow;

            // История: вне failsafe-области Above — сбой приёма не должен обнулять
            // снимок и уводить вентиляторы в аварию. Record() не бросает; вызов под
            // _gate допустим, потому что внутри стора только in-memory-операции.
            history.Record(_sampledAt, _last);

            return _last;
        }
    }

    /// <summary>
    /// Вернуть снимок. Обновляет его только если он старше <paramref name="maxAge"/>,
    /// поэтому обычный запрос API не блокируется на секунды.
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
