namespace CvSU.Ais.Desktop.Services;

/// <summary>The single source of online/offline truth for the app. Wraps the built-in
/// <see cref="Microsoft.Maui.Networking.IConnectivity"/> behind an interface so view models
/// and the API client depend on an abstraction (testable, mockable) rather than the static.
/// Also reconciles from real call outcomes — connectivity status can lag an actual socket
/// drop, so a failed live request latches "soft offline" until the next success or change.</summary>
public interface IConnectivityService
{
    bool IsOnline { get; }
    event Action? Changed;

    /// <summary>A live API call failed at the transport layer — treat as offline until proven otherwise.</summary>
    void NoteTransportFailure();

    /// <summary>A live API call succeeded — clear any soft-offline latch.</summary>
    void NoteTransportSuccess();
}
