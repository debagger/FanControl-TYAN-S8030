using FanControl.Ipmi;

namespace FanControl.Service;

/// <summary>
/// Lazily opens the IPMI channel and remembers why it failed.
/// <para>
/// The service must start even when the BMC is unreachable: a failed start would leave the
/// fans untouched but also invisible, and the operator could not tell "no fans" from
/// "service is down". Availability is therefore reported through the API instead of
/// throwing during dependency resolution.
/// </para>
/// </summary>
public sealed class IpmiAccessor : IDisposable
{
    private readonly Lock _gate = new();
    private WmiIpmiTransport? _transport;
    private string? _error;
    private bool _attempted;

    public string? Error
    {
        get { lock (_gate) return _error; }
    }

    public bool IsAvailable
    {
        get { lock (_gate) return _transport is not null; }
    }

    /// <summary>Returns the open transport, or null with <see cref="Error"/> set.</summary>
    public IIpmiTransport? TryGetTransport()
    {
        lock (_gate)
        {
            if (_attempted) return _transport;
            _attempted = true;

            try
            {
                _transport = new WmiIpmiTransport();
                _error = null;
            }
            catch (IpmiUnavailableException ex)
            {
                _transport = null;
                _error = ex.Message;
            }

            return _transport;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _transport?.Dispose();
            _transport = null;
        }
    }
}
