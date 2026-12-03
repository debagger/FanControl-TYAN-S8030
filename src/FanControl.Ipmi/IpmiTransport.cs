using System.Management;

namespace FanControl.Ipmi;

/// <summary>Raised when in-band IPMI is not available on this host.</summary>
public sealed class IpmiUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>An IPMI reply with the completion code split out from the payload.</summary>
public readonly record struct IpmiResponse(byte CompletionCode, byte[] Data)
{
    public bool IsSuccess => CompletionCode == 0;

    /// <summary>Human-readable form of the standard completion codes we actually hit.</summary>
    public string Describe() => CompletionCode switch
    {
        0x00 => "ok",
        0xC0 => "node busy",
        0xC1 => "invalid command",
        0xC2 => "invalid command for this LUN",
        0xC7 => "request data length invalid",
        0xC8 => "request data field length limit exceeded",
        0xC9 => "parameter out of range",
        0xCB => "sensor/record not present",
        0xCC => "invalid data field in request",
        0xFF => "unspecified error",
        _ => $"completion code 0x{CompletionCode:X2}",
    };
}

/// <summary>Raw IPMI over the Windows in-band driver (KCS at I/O 0xCA2 on this board).</summary>
public interface IIpmiTransport : IDisposable
{
    IpmiResponse Send(byte netFunction, byte command, byte[]? requestData = null);
}

/// <summary>
/// Talks to the BMC through <c>IPMIDrv.sys</c> via the WMI class <c>root\wmi:Microsoft_IPMI</c>.
/// <para>
/// Requires an elevated token or LocalSystem: the method reaches kernel I/O port space.
/// </para>
/// <para>
/// Two behaviours here are not obvious and were established empirically on this firmware:
/// the completion code is returned as element 0 of ResponseData, and a single instance of the
/// class is reused for the whole lifetime because creating it is comparatively expensive.
/// </para>
/// </summary>
public sealed class WmiIpmiTransport : IIpmiTransport
{
    private const byte BmcResponderAddress = 0x20;

    private readonly ManagementObject _ipmi;
    private readonly Lock _gate = new();
    private bool _disposed;

    public WmiIpmiTransport()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\wmi"),
                new ObjectQuery("SELECT * FROM Microsoft_IPMI"));

            foreach (ManagementBaseObject candidate in searcher.Get())
            {
                _ipmi = (ManagementObject)candidate;
                break;
            }
        }
        catch (ManagementException ex)
        {
            throw new IpmiUnavailableException(
                "Не удалось открыть root\\wmi:Microsoft_IPMI. Запустите приложение от имени администратора.", ex);
        }

        if (_ipmi is null)
        {
            throw new IpmiUnavailableException(
                "Класс Microsoft_IPMI не найден. Драйвер IPMIDrv.sys не загружен или у процесса нет прав администратора.");
        }
    }

    public IpmiResponse Send(byte netFunction, byte command, byte[]? requestData = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        requestData ??= [];

        lock (_gate)
        {
            try
            {
                using var inParams = _ipmi.GetMethodParameters("RequestResponse");
                inParams["NetworkFunction"] = netFunction;
                inParams["Command"] = command;
                inParams["Lun"] = (byte)0;
                inParams["ResponderAddress"] = BmcResponderAddress;
                inParams["RequestData"] = requestData;
                inParams["RequestDataSize"] = (uint)requestData.Length;

                using var outParams = _ipmi.InvokeMethod("RequestResponse", inParams, null);

                var completionCode = outParams["CompletionCode"] is { } cc ? Convert.ToByte(cc) : (byte)0xFF;
                var raw = outParams["ResponseData"] as byte[] ?? [];

                // Element 0 is the completion code; the actual payload starts at index 1.
                var payload = raw.Length > 1 ? raw[1..] : [];

                return new IpmiResponse(completionCode, payload);
            }
            catch (ManagementException ex)
            {
                throw new IpmiUnavailableException($"IPMI-запрос не выполнен: {ex.Message}", ex);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ipmi.Dispose();
    }
}
