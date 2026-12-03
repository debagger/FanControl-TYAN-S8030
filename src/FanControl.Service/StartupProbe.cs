using FanControl.Core;

namespace FanControl.Service;

/// <summary>
/// Перепроверка каналов после запуска службы.
/// <para>
/// Возможности канала могут измениться, пока служба не работала: заменили 3-контактный
/// вентилятор на 4-контактный, вставили вентилятор в пустой разъём. Сохранённый результат
/// в этом случае устарел, и интерфейс продолжал бы блокировать управление исправным каналом.
/// </para>
/// <para>
/// Проверяются каналы без вердикта и каналы, помеченные как неуправляемые. Первый запуск
/// после установки заполняет таблицу целиком (около двадцати секунд на канал), дальше
/// перепроверяются только заблокированные — рабочие каналы трогать незачем, их проверка
/// была бы слышна при каждой загрузке. Каналы под авторегулированием не проверяются:
/// там уставкой управляет цикл.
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
            .Where(f => !f.IsAuto &&
                        f.Capability is FanCapability.Unknown or FanCapability.NotControllable or FanCapability.NoFan)
            .ToList();

        if (candidates.Count == 0) return;

        logger.LogInformation("Проверка каналов после запуска: {Count}", candidates.Count);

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
