using FanControl.Core;

namespace FanControl.Service;

/// <summary>Снимок последнего такта регулирования для API и трея.</summary>
public sealed record RegulationSnapshot(
    IReadOnlyDictionary<int, FanDecision> Decisions,
    DateTimeOffset? LastTick,
    string? Error,
    int PeriodSeconds)
{
    public bool Active => LastTick is not null;
}

/// <summary>
/// Разделяемое состояние между циклом регулирования и HTTP-слоем.
/// Цикл пишет, API читает; всё под одной блокировкой, потому что такт и запрос
/// могут совпасть во времени.
/// </summary>
public sealed class RegulationRuntime
{
    private readonly Lock _gate = new();
    private IReadOnlyDictionary<int, FanDecision> _decisions = new Dictionary<int, FanDecision>();
    private DateTimeOffset? _lastTick;
    private string? _error;
    private int _periodSeconds = 2;

    public void Report(IReadOnlyDictionary<int, FanDecision> decisions, DateTimeOffset at, string? error, int periodSeconds)
    {
        lock (_gate)
        {
            _decisions = decisions;
            _lastTick = at;
            _error = error;
            _periodSeconds = periodSeconds;
        }
    }

    public RegulationSnapshot Snapshot()
    {
        lock (_gate) return new RegulationSnapshot(_decisions, _lastTick, _error, _periodSeconds);
    }
}
