using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>
/// The sign-in screen's state. Authentication is Frappe's OAuth2 Authorization-Code + PKCE flow
/// (see docs/SSO_DESIGN.md; Frappe client_id <c>hfv5anoqsp</c>), driven by
/// <see cref="FrappeAuthClient"/>:
///
///   • <b>Google</b> — only when an admin has configured a Frappe "Social Login Key"
///     (<see cref="GoogleAvailable"/>, discovered on appearing).
///   • <b>Frappe</b> — username/password on Frappe's own login page (the always-available
///     path). Both buttons open the SAME Frappe authorize page; the user picks how to identify.
///
/// "Continue in dev mode" stays for working without a Frappe server (offline UI work); it enters
/// on the editable dev <see cref="Session"/> identity and the service's DevHeader scheme.
/// </summary>
public partial class LoginViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly FrappeAuthClient _auth;

    /// <summary>Raised when sign-in succeeds; the host swaps the window to the main Shell.</summary>
    public event Action? SignedIn;

    public LoginViewModel(Session session, FrappeAuthClient auth)
    {
        _session = session;
        _auth = auth;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    /// <summary>True when a Frappe Google Social Login Key is configured. Discovered from Frappe
    /// on appearing; false (Frappe-only fallback) if Frappe is unreachable.</summary>
    [ObservableProperty] public partial bool GoogleAvailable { get; set; }

    [ObservableProperty] public partial string? Status { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>Discover whether the Google button should show. Called from the page on appearing.</summary>
    public async Task DiscoverProvidersAsync()
    {
        try { GoogleAvailable = await _auth.IsGoogleAvailableAsync(); }
        catch (Exception ex) { AppLog.Error(ex, "discovering Google provider"); GoogleAvailable = false; }
    }

    [RelayCommand]
    private Task SignInWithGoogleAsync() => SignInAsync("Opening Google sign-in…");

    [RelayCommand]
    private Task SignInWithFrappeAsync() => SignInAsync("Opening Frappe sign-in…");

    private async Task SignInAsync(string status)
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = null;
        Status = status;
        try
        {
            var result = await _auth.SignInAsync();
            Status = "Loading your profile…";
            var info = await _auth.GetUserInfoAsync(result.AccessToken);
            await _session.SignInWithTokenAsync(result.AccessToken, result.RefreshToken, info.Email, info.Roles);
            SignedIn?.Invoke();
        }
        catch (OperationCanceledException)
        {
            AppLog.Warn("Sign-in cancelled by the user.");
            Error = "Sign-in was cancelled.";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "interactive sign-in");
            Error = $"Sign-in failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            Status = null;
        }
    }

    /// <summary>Enter on the editable dev identity (no Frappe token) — for offline UI work or
    /// when no Frappe server is available. The service must be running its DevHeader scheme.
    /// Clears any stale SSO token first: otherwise a leftover token in SecureStorage keeps the
    /// session in token mode, the app sends a dead Bearer, 401s, and bounces back to login.</summary>
    [RelayCommand]
    private void ContinueInDevMode()
    {
        _session.ClearTokens();
        SignedIn?.Invoke();
    }
}
