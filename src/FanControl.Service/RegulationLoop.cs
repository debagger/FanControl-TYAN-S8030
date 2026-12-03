using System.Diagnostics;
using System.Globalization;
using System.Text;
using FanControl.Core;
using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>
/// Цикл регулирования: опрос датчиков, расчёт уставки, запись скважности.
/// <para>
/// Работает с момента запуска службы — отдельного «включить регулирование» нет.
/// Управляются только вентиляторы с источниками температуры; остальные каналы служба
/// не трогает вообще, чтобы ручные настройки не перебивались.
/// </para>
/// <para>
/// Каждый такт пишется в CSV в <c>%ProgramData%\FanControl\logs</c>: это единственный
/// способ проверить на практике, есть ли автоколебания, и подобрать полосу.
/// </para>
/// </summary>
public sealed class RegulationLoop(
    SettingsStore store,
    SensorSampler sampler,
    IpmiAccessor ipmi,
    RegulationRuntime runtime,
    ILogger<RegulationLoop> logger) : BackgroundService
{
    private readonly Dictionary<int, (FanConfig Config, FanController Controller)> _controllers = [];
    private readonly Dictionary<int, int> _lastWritten = [];
    private string? _csvPath;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Цикл регулирования запущен, каталог журналов: {Directory}", store.LogDirectory);

        var sinceLastTick = Stopwatch.GetTimestamp();

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var elapsed = Stopwatch.GetElapsedTime(sinceLastTick);
                sinceLastTick = Stopwatch.GetTimestamp();

                var settings = store.Current;
                var period = TimeSpan.FromSeconds(Math.Clamp(settings.PeriodSeconds, 1, 60));
                var tickStart = Stopwatch.GetTimestamp();

                try
                {
                    Tick(settings, elapsed);
                }
                catch (Exception ex)
                {
                    // Один сбойный такт не должен убивать цикл: вентиляторы продолжат
                    // управляться на следующем.
                    logger.LogError(ex, "Сбой такта регулирования");
                    runtime.Report(new Dictionary<int, FanDecision>(), DateTimeOffset.Now, ex.Message, settings.PeriodSeconds);
                }

                // Период считается от начала такта: чтение датчиков уже съело часть времени.
                var remaining = period - Stopwatch.GetElapsedTime(tickStart);
                if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;

                try
                {
                    await Task.Delay(remaining, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            DriveToFullSpeed();
        }
    }

    private void Tick(FanControlSettings settings, TimeSpan elapsed)
    {
        var transport = ipmi.TryGetTransport();
        if (transport is null)
        {
            runtime.Report(new Dictionary<int, FanDecision>(), DateTimeOffset.Now, ipmi.Error, settings.PeriodSeconds);
            logger.LogWarning("IPMI недоступен, регулирование пропущено: {Error}", ipmi.Error);
            return;
        }

        // Чтение всех датчиков BMC занимает секунды, поэтому выдерживаем период
        // как «начало такта к началу следующего», а не «чтение + пауза».
        var readings = sampler.Refresh();

        var actuator = new OemFanActuator(transport);
        var decisions = new Dictionary<int, FanDecision>();

        foreach (var fan in settings.Fans)
        {
            if (!fan.IsAuto) continue;

            var controller = GetController(fan);
            var decision = controller.Update(readings, elapsed);
            decisions[fan.Channel] = decision;

            // Пишем только при изменении: лишние запросы к BMC на этой прошивке
            // бессмысленны и удлиняют такт.
            if (_lastWritten.TryGetValue(fan.Channel, out var written) && written == decision.DutyPercent)
                continue;

            var result = actuator.SetDuty(fan.Channel, decision.DutyPercent);
            if (result.IsSuccess)
            {
                _lastWritten[fan.Channel] = decision.DutyPercent;
            }
            else
            {
                logger.LogWarning("Запись канала {Channel} ({Duty}%) отклонена BMC: 0x{Code:X2}",
                    fan.Channel, decision.DutyPercent, result.CompletionCode);
            }
        }

        AppendCsv(decisions);
        runtime.Report(decisions, DateTimeOffset.Now, null, settings.PeriodSeconds);
    }

    private FanController GetController(FanConfig fan)
    {
        if (_controllers.TryGetValue(fan.Channel, out var existing) && ReferenceEquals(existing.Config, fan))
            return existing.Controller;

        // Настройки поменялись: сохраняем текущую скважность как стартовую, иначе
        // правка порога вызывала бы скачок к 100 %.
        var initial = _controllers.TryGetValue(fan.Channel, out var previous)
            ? previous.Controller.CurrentDuty
            : _lastWritten.TryGetValue(fan.Channel, out var last) ? last : 100;
        var controller = new FanController(fan.ToFanSettings(), initial);
        _controllers[fan.Channel] = (fan, controller);

        logger.LogInformation("Канал {Channel} ({Header}): авторегулирование, минимум {Min}%",
            fan.Channel, fan.Header, fan.MinPercent);

        return controller;
    }

    /// <summary>Остановка службы: оставить вентиляторы на полных оборотах, а не «как было».</summary>
    private void DriveToFullSpeed()
    {
        try
        {
            var transport = ipmi.TryGetTransport();
            if (transport is null) return;

            var actuator = new OemFanActuator(transport);
            foreach (var fan in store.Current.Fans.Where(f => f.IsAuto))
            {
                var result = actuator.SetDuty(fan.Channel, 100);
                logger.LogInformation("Остановка: канал {Channel} -> 100% (CC=0x{Code:X2})", fan.Channel, result.CompletionCode);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось перевести вентиляторы на 100% при остановке");
        }
    }

    private void AppendCsv(Dictionary<int, FanDecision> decisions)
    {
        if (decisions.Count == 0) return;

        try
        {
            _csvPath ??= Path.Combine(store.LogDirectory, $"control-{DateTime.Now:yyyyMMdd}.csv");

            var isNew = !File.Exists(_csvPath);
            var builder = new StringBuilder();

            if (isNew)
                builder.AppendLine("time;channel;duty;hottestC;failsafe;reason");

            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            foreach (var (channel, decision) in decisions)
            {
                builder.Append(stamp).Append(';')
                    .Append(channel).Append(';')
                    .Append(decision.DutyPercent).Append(';')
                    .Append(decision.HottestC?.ToString("0.0", CultureInfo.InvariantCulture) ?? string.Empty).Append(';')
                    .Append(decision.Failsafe ? 1 : 0).Append(';')
                    .Append(decision.Reason)
                    .AppendLine();
            }

            File.AppendAllText(_csvPath, builder.ToString());
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Журнал регулирования недоступен");
        }
    }
}
