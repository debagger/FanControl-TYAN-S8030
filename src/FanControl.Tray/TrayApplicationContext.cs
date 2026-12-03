using System.Diagnostics;
using System.Net.Http;
using System.ServiceProcess;
using System.Text.Json;

namespace FanControl.Tray;

/// <summary>
/// Notification-area shell for the FanControl service.
/// <para>
/// Deliberately thin: it never touches the BMC itself. Sensors come from the service over
/// loopback HTTP, and service lifecycle is delegated to the SCM. That keeps the tray running
/// as a normal user - only the lifecycle actions prompt for elevation, via <c>sc.exe</c>.
/// </para>
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private const string ServiceName = "FanControlService";
    private const string ServiceDisplayName = "FanControl - управление вентиляторами";
    private const string BaseUrl = "http://127.0.0.1:5080";
    private const int PollIntervalMs = 4000;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _startItem;
    private readonly ToolStripMenuItem _stopItem;
    private readonly ToolStripMenuItem _installItem;
    private readonly ToolStripMenuItem _uninstallItem;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };

    private string _summary = "служба не отвечает";
    private bool _serviceReachable;
    private ServiceControllerStatus? _serviceStatus;

    public TrayApplicationContext()
    {
        _statusItem = new ToolStripMenuItem("Служба: проверка…") { Enabled = false };
        _openItem = new ToolStripMenuItem("Открыть интерфейс", null, (_, _) => OpenUi())
        {
            Font = new Font(SystemFonts.MenuFont ?? SystemFonts.DefaultFont, FontStyle.Bold),
        };
        _startItem = new ToolStripMenuItem("Запустить службу", null, (_, _) => RunElevated("sc.exe", $"start \"{ServiceName}\""));
        _stopItem = new ToolStripMenuItem("Остановить службу", null, (_, _) => RunElevated("sc.exe", $"stop \"{ServiceName}\""));
        _installItem = new ToolStripMenuItem("Установить службу…", null, (_, _) => InstallService());
        _uninstallItem = new ToolStripMenuItem("Удалить службу…", null, (_, _) => UninstallService());
        var exitItem = new ToolStripMenuItem("Выход", null, (_, _) => ExitThread());

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(
        [
            _statusItem,
            new ToolStripSeparator(),
            _openItem,
            new ToolStripSeparator(),
            _startItem,
            _stopItem,
            new ToolStripSeparator(),
            _installItem,
            _uninstallItem,
            new ToolStripSeparator(),
            exitItem,
        ]);
        menu.Opening += (_, _) => RefreshMenuState();

        _notifyIcon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "FanControl",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _notifyIcon.DoubleClick += (_, _) => OpenUi();

        _timer = new System.Windows.Forms.Timer { Interval = PollIntervalMs };
        _timer.Tick += OnTick;
        _timer.Start();

        _ = RefreshAsync();
    }

    private static Icon LoadIcon()
    {
        var extracted = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        return extracted ?? SystemIcons.Application;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            // A tray applet must never surface an unhandled exception dialog.
            _summary = "ошибка опроса";
            UpdateVisuals($"ошибка: {ex.Message}");
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            using var response = await _http.GetAsync($"{BaseUrl}/api/sensors").ConfigureAwait(true);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            var sensors = JsonSerializer.Deserialize<List<SensorDto>>(json, JsonOptions) ?? [];

            var tctl = sensors.FirstOrDefault(s => s.Kind == "Temperature" && s.Name.StartsWith("CPU_Tctl", StringComparison.Ordinal));
            var cpuFan = sensors.FirstOrDefault(s => s.Kind == "Rpm" && s.Name.StartsWith("CPU_FAN", StringComparison.Ordinal));

            _serviceReachable = true;
            _summary = tctl is null && cpuFan is null
                ? "служба работает"
                : $"CPU {tctl?.Value:0.0}°C · {cpuFan?.Value:0} RPM";

            UpdateVisuals(_summary);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _serviceReachable = false;
            _summary = "служба не отвечает";
            UpdateVisuals(_summary);
        }
    }

    private void UpdateVisuals(string text)
    {
        // NotifyIcon.Text is capped at 63 characters by the shell.
        var tooltip = text.Length > 60 ? text[..60] : text;
        _notifyIcon.Text = $"FanControl — {tooltip}";
    }

    private void RefreshMenuState()
    {
        _serviceStatus = QueryServiceStatus();

        var installed = _serviceStatus is not null;
        var running = _serviceStatus is ServiceControllerStatus.Running;

        _statusItem.Text = installed
            ? $"Служба: {Describe(_serviceStatus!.Value)} · {_summary}"
            : $"Служба не установлена · {_summary}";

        _startItem.Enabled = installed && !running;
        _stopItem.Enabled = installed && running;
        _installItem.Enabled = !installed && ResolveServiceExe() is not null;
        _uninstallItem.Enabled = installed;
        _openItem.Enabled = _serviceReachable || running;
    }

    private static string Describe(ServiceControllerStatus status) => status switch
    {
        ServiceControllerStatus.Running => "работает",
        ServiceControllerStatus.Stopped => "остановлена",
        ServiceControllerStatus.StartPending => "запускается",
        ServiceControllerStatus.StopPending => "останавливается",
        ServiceControllerStatus.Paused => "приостановлена",
        _ => status.ToString(),
    };

    private static ServiceControllerStatus? QueryServiceStatus()
    {
        try
        {
            using var controller = new ServiceController(ServiceName);
            return controller.Status;
        }
        catch (InvalidOperationException)
        {
            // Service is not registered with the SCM.
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The service binary is expected next to the tray, or in a sibling "service" folder.</summary>
    private static string? ResolveServiceExe()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "FanControl.Service.exe");
        if (File.Exists(beside)) return beside;

        var sibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "service", "FanControl.Service.exe"));
        return File.Exists(sibling) ? sibling : null;
    }

    private void InstallService()
    {
        var exe = ResolveServiceExe();
        if (exe is null) return;

        RunElevated("sc.exe", $"create \"{ServiceName}\" binPath= \"{exe}\" start= auto DisplayName= \"{ServiceDisplayName}\"");
        RunElevated("sc.exe", $"description \"{ServiceName}\" \"Адаптивное управление вентиляторами TYAN S8030\"");
    }

    private void UninstallService()
    {
        RunElevated("sc.exe", $"stop \"{ServiceName}\"");
        RunElevated("sc.exe", $"delete \"{ServiceName}\"");
    }

    /// <summary>SCM changes need administrator rights; prompt instead of running the tray elevated.</summary>
    private static void RunElevated(string fileName, string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The user declined the UAC prompt; nothing to do.
        }
    }

    private static void OpenUi() =>
        Process.Start(new ProcessStartInfo(BaseUrl) { UseShellExecute = true });

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Stop();
            _timer.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _http.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed record SensorDto(string Name, string Kind, double Value, string Unit);
}
