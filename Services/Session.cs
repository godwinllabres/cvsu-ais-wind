namespace CvSU.Ais.Desktop.Services;

/// <summary>
/// The signed-in identity. Two modes coexist:
///
///   • <b>Token mode</b> (production SSO) — a Frappe-issued OAuth access token held in
///     <see cref="SecureStorage"/>; <see cref="User"/>/<see cref="Roles"/> come from Frappe's
///     userinfo. The token is sent to the ASP.NET service as a Bearer (see AuthHeaderHandler),
///     which validates it via Frappe introspection (SSO Step 2).
///   • <b>Dev mode</b> (no token) — an editable <c>X-User</c>/<c>X-Roles</c> identity persisted
///     to <see cref="Preferences"/>, the stand-in used before SSO is configured. Segregation of
///     Duties is still enforced server-side, so this is convenience, not a bypass.
///
/// <see cref="AccessToken"/> being non-null is what selects token mode in the header handler.
/// </summary>
public sealed class Session
{
    /// <summary>The roles the dev identity editor can toggle (production roles come from Frappe).
    /// These match the role strings the ASP.NET service's authorization policies gate on
    /// (DvRoles / BudgetRoles in the backend).</summary>
    public static readonly IReadOnlyList<string> AllRoles =
        ["Accounting Clerk", "Accountant", "Head of Agency", "Cashier", "Budget Officer"];

    private const string UserKey = "session.user";
    private const string RolesKey = "session.roles";
    internal const string TokenKey = "frappe.access_token";
    internal const string RefreshTokenKey = "frappe.refresh_token";

    public Session()
    {
        User = Preferences.Get(UserKey, "approver01");
        var saved = Preferences.Get(RolesKey, "");
        Roles = string.IsNullOrWhiteSpace(saved)
            ? ["Accounting Clerk", "Accountant", "Head of Agency", "Cashier", "Budget Officer"]
            : [.. saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    public string User { get; private set; }
    public List<string> Roles { get; private set; }
    public string Summary => $"{User} · {string.Join(", ", Roles)}";

    /// <summary>The Frappe access token when signed in via SSO; null in dev mode.</summary>
    public string? AccessToken { get; private set; }

    /// <summary>The Frappe refresh token, used to mint a new access token when it expires
    /// (see <see cref="FrappeAuthClient.RefreshAsync"/>). Null in dev mode or if Frappe issued none.</summary>
    public string? RefreshToken { get; private set; }

    public bool IsTokenMode => !string.IsNullOrEmpty(AccessToken);

    public event Action? Changed;

    /// <summary>Raised when the token (and refresh token) are no longer accepted — the app should
    /// return to the login screen. Fired by the API pipeline when a silent refresh fails.</summary>
    public event Action? Expired;

    public bool HasRole(string role) => Roles.Contains(role);

    /// <summary>Rehydrate the SSO tokens from SecureStorage at startup. The constructor restores the
    /// dev identity (User/Roles from Preferences) but tokens live in SecureStorage and must be
    /// reloaded explicitly — otherwise after an app restart AccessToken/RefreshToken are null,
    /// <see cref="IsTokenMode"/> is false, no Bearer is sent, and the first call 401s with no silent
    /// refresh (the "Unauthorized" seen on Collections). Call once before the first API call.</summary>
    public async Task RestoreAsync()
    {
        try
        {
            AccessToken = await SecureStorage.Default.GetAsync(TokenKey);
            RefreshToken = await SecureStorage.Default.GetAsync(RefreshTokenKey);
        }
        catch (Exception ex)
        {
            // SecureStorage can throw on some platforms if the keystore is unavailable — treat as
            // "no stored token" (the user re-authenticates) rather than crashing startup.
            AppLog.Error(ex, "restoring tokens from SecureStorage");
            AccessToken = null;
            RefreshToken = null;
        }
        if (IsTokenMode) Changed?.Invoke();
    }

    /// <summary>Signal that the session can no longer authenticate. Clears the now-dead tokens
    /// first (so the app drops to DevHeader mode and a restart won't re-enter token mode and
    /// bounce), then marshals the return-to-login to the UI thread.</summary>
    public void NotifyExpired()
    {
        ClearTokens();
        MainThread.BeginInvokeOnMainThread(() => Expired?.Invoke());
    }

    /// <summary>Records a successful Frappe SSO sign-in: persist the tokens to SecureStorage and
    /// adopt the real identity + roles from Frappe's userinfo.</summary>
    public async Task SignInWithTokenAsync(
        string accessToken, string? refreshToken, string user, IEnumerable<string> roles)
    {
        AccessToken = accessToken;
        RefreshToken = refreshToken;
        User = string.IsNullOrWhiteSpace(user) ? "unknown" : user;
        Roles = [.. roles];
        await SecureStorage.Default.SetAsync(TokenKey, accessToken);
        if (!string.IsNullOrEmpty(refreshToken))
            await SecureStorage.Default.SetAsync(RefreshTokenKey, refreshToken);
        Changed?.Invoke();
    }

    /// <summary>Replace the tokens after a silent refresh (the identity/roles are unchanged).
    /// Persists the new values; Frappe may have rotated the refresh token.</summary>
    public async Task UpdateTokensAsync(string accessToken, string? refreshToken)
    {
        AccessToken = accessToken;
        RefreshToken = refreshToken;
        await SecureStorage.Default.SetAsync(TokenKey, accessToken);
        if (!string.IsNullOrEmpty(refreshToken))
            await SecureStorage.Default.SetAsync(RefreshTokenKey, refreshToken);
        // No Changed event: the visible identity (user + roles) hasn't changed.
    }

    public void SetUser(string? user)
    {
        user = (user ?? "").Trim();
        if (user.Length == 0 || user == User) return;
        User = user;
        Preferences.Set(UserKey, User);
        Changed?.Invoke();
    }

    public void SetRole(string role, bool enabled)
    {
        if (enabled == Roles.Contains(role)) return;
        if (enabled) Roles.Add(role); else Roles.Remove(role);
        Preferences.Set(RolesKey, string.Join(",", Roles));
        Changed?.Invoke();
    }

    /// <summary>Drop only the SSO tokens (leaving the dev identity intact) so the session falls
    /// back to dev-header mode. Used when entering "Continue in dev mode" and when a token is
    /// confirmed dead (silent refresh failed): without this, a stale token in SecureStorage keeps
    /// <see cref="IsTokenMode"/> true, so the app keeps sending a dead Bearer, 401s on the first
    /// call, and bounces back to login in a loop. Clearing the tokens flips the app to DevHeader
    /// mode cleanly.</summary>
    public void ClearTokens()
    {
        if (AccessToken is null && RefreshToken is null) return;
        AccessToken = null;
        RefreshToken = null;
        SecureStorage.Default.Remove(TokenKey);
        SecureStorage.Default.Remove(RefreshTokenKey);
        Changed?.Invoke();
    }

    /// <summary>Forget the current identity. Clears the SSO tokens from SecureStorage and the
    /// persisted dev identity. (Token revocation is done by the caller before this — best-effort.)</summary>
    public void SignOut()
    {
        AccessToken = null;
        RefreshToken = null;
        SecureStorage.Default.Remove(TokenKey);
        SecureStorage.Default.Remove(RefreshTokenKey);
        Preferences.Remove(UserKey);
        Preferences.Remove(RolesKey);
        Changed?.Invoke();
    }
}
