using FanControl.Core;

namespace FanControl.Service;

/// <summary>
/// Однократная перепроверка каналов после запуска службы.
/// <para>
/// Возможности канала могут измениться, пока служба не работала: заменили 3-контактный
/// вентилятор на 4-контактный, вставили вентилятор в пустой разъём. Сохранённый результат
/// в этом случае устарел, и интерфейс продолжал бы блокировать управление исправным каналом.
/// </para>
/// <para>
/// Перепроверяются только каналы, помеченные как неуправляемые: для них проверка
/// беззвучна (3-контактный вентилятор на ШИМ не реагирует, пустой разъём молчит),
/// и это ровно те каналы, которые может «починить» замена железа. Рабочие каналы
/// не трогаем — там проверка была бы слышна и бессмысленна.
/// </para>
/// </summary>
public sealed class StartupProbe(
    SettingsStore store,
    ChannelProbe probe,
    ILogger<StartupProbe> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Даём службе подняться и снять первый снимок датчиков: проверке нужны обороты.
            await Task.Delay(StartupDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var candidates = store.Current.Fans
            .Where(f => !f.IsAuto && f.Capability is FanCapability.NotControllable or FanCapability.NoFan)
            .ToList();

        if (candidates.Count == 0) return;

        logger.LogInformation("Перепроверка каналов после запуска: {Count}", candidates.Count);

        foreach (var fan in candidates)
        {
            if (stoppingToken.IsCancellationRequested) return;

            try
            {
                var result = await probe.RunAsync(fan, stoppingToken);
                fan.Capability = result.Capability;
                store.Replace(store.Current);

                logger.LogInformation(
                    "Канал {Channel} ({Header}): {Capability}",
                    fan.Channel, fan.Header, result.Capability);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // Проверка не должна мешать регулированию: следующий запуск повторит.
                logger.LogWarning(ex, "Перепроверка канала {Channel} не удалась", fan.Channel);
            }
        }
    }
}
