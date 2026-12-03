using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>Итог проверки канала.</summary>
public sealed record ProbeResult(FanCapability Capability, int? RpmHigh, int? RpmLow, string Message);

/// <summary>
/// Проверяет, реагирует ли вентилятор на скважность.
/// <para>
/// Плата не сообщает, что подключено к разъёму. 3-контактный вентилятор питается
/// напряжением и на ШИМ не отвечает, поэтому единственный достоверный признак —
/// изменить скважность и посмотреть на тахометр.
/// </para>
/// <para>
/// Проверка шумная и занимает около двадцати секунд, поэтому запускается только
/// вручную и только для канала в ручном режиме: в авторежиме цикл перебивал бы уставку.
/// В конце восстанавливается сохранённая ручная скважность.
/// </para>
/// </summary>
public sealed class ChannelProbe(IpmiAccessor ipmi, SensorSampler sampler, ILogger<ChannelProbe> logger)
{
    private const int HighDuty = 100;
    private const int LowDuty = 30;

    /// <summary>Пауза после смены уставки: телеметрия оборотов отстаёт на 2–6 с.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(9);

    public async Task<ProbeResult> RunAsync(FanConfig fan, CancellationToken cancellationToken)
    {
        var transport = ipmi.TryGetTransport()
            ?? throw new IpmiUnavailableException(ipmi.Error ?? "IPMI недоступен");

        var actuator = new OemFanActuator(transport);

        int? ReadRpm()
        {
            var readings = sampler.Get(TimeSpan.FromSeconds(6));
            var sensor = readings.FirstOrDefault(r =>
                r.Kind == SensorKind.Rpm &&
                string.Equals(SensorNaming.Normalize(r.Name), fan.Header, StringComparison.OrdinalIgnoreCase));

            return sensor is null ? null : (int)Math.Round(sensor.Value);
        }

        logger.LogInformation("Проверка канала {Channel} ({Header})", fan.Channel, fan.Header);

        try
        {
            actuator.SetDuty(fan.Channel, HighDuty);
            await Task.Delay(Settle, cancellationToken);
            var rpmHigh = ReadRpm();

            actuator.SetDuty(fan.Channel, LowDuty);
            await Task.Delay(Settle, cancellationToken);
            var rpmLow = ReadRpm();

            if (rpmHigh is null or 0)
            {
                return new ProbeResult(
                    FanCapability.NoFan,
                    rpmHigh,
                    rpmLow,
                    "Обороты не читаются: на канале нет вентилятора либо датчик не отвечает.");
            }

            // Допуск 15 %: тахометр шумит, а 3-контактный вентилятор держит обороты
            // практически неизменными.
            var responded = rpmLow is not null && rpmLow <= rpmHigh * 0.85;

            return responded
                ? new ProbeResult(FanCapability.Controllable, rpmHigh, rpmLow,
                    $"Канал управляется: {rpmHigh} → {rpmLow} rpm при 100 → {LowDuty} %.")
                : new ProbeResult(FanCapability.NotControllable, rpmHigh, rpmLow,
                    $"Обороты не изменились ({rpmHigh} → {rpmLow} rpm): вероятно, 3-контактный вентилятор или ШИМ не подключён.");
        }
        finally
        {
            var restore = Math.Clamp(fan.ManualPercent, 0, 100);
            var result = actuator.SetDuty(fan.Channel, restore);
            logger.LogInformation(
                "Проверка канала {Channel} завершена, восстановлено {Duty}% (CC=0x{Code:X2})",
                fan.Channel, restore, result.CompletionCode);
        }
    }
}
