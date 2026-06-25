using Microsoft.Maui.Networking;

namespace CvSU.Ais.Desktop.Services;

/// <summary>Online/offline truth over the built-in MAUI <see cref="IConnectivity"/>.
/// <see cref="NetworkAccess.Internet"/> means online; anything else is offline. A transport
/// failure on a live call latches soft-offline (the OS connectivity state can lag a real
/// socket drop), cleared by the next successful call or a genuine connectivity change.</summary>
public sealed class ConnectivityService : IConnectivityService, IDisposable
{
    private readonly IConnectivity _connectivity;
    private bool _transportSoftOffline;

    public ConnectivityService(IConnectivity connectivity)
    {
        _connectivity = connectivity;
        _connectivity.ConnectivityChanged += OnConnectivityChanged;
    }

    public bool IsOnline =>
        _connectivity.NetworkAccess == NetworkAccess.Internet && !_transportSoftOffline;

    public event Action? Changed;

    public void NoteTransportFailure()
    {
        if (_transportSoftOffline) return;
        _transportSoftOffline = true;
        Changed?.Invoke();
    }

    public void NoteTransportSuccess()
    {
        if (!_transportSoftOffline) return;
        _transportSoftOffline = false;
        Changed?.Invoke();
    }

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        // A real connectivity transition clears the soft-offline latch and re-evaluates.
        _transportSoftOffline = false;
        Changed?.Invoke();
    }

    public void Dispose() => _connectivity.ConnectivityChanged -= OnConnectivityChanged;
}
