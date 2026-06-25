using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace CvSU.Ais.Desktop.Services;

/// <summary>
/// Drives the OAuth2 Authorization-Code + PKCE flow against Frappe's built-in OAuth2 provider
/// (the "Frappe issues, service trusts" model — see cvsu-ais-desktop/docs/SSO_DESIGN.md). The
/// user authenticates on Frappe's own login page (Frappe username/password, or "Login with
/// Google" when an admin has configured a Social Login Key); we exchange the returned code for
/// an opaque access token. The token is what the desktop sends to the ASP.NET service, which
/// validates it via Frappe's introspection endpoint (SSO Step 2).
///
/// WHY a loopback listener and not MAUI <c>WebAuthenticator</c>: on the unpackaged WinUI head
/// (<c>WindowsPackageType=None</c>) WebAuthenticator's app-protocol callback is not supported.
/// RFC 8252 "OAuth for Native Apps" sanctions a transient localhost HTTP listener as the
/// redirect target, which works unpackaged and matches the loopback redirect_uri registered on
/// the Frappe OAuth client (<c>http://localhost:53682/oauth/callback</c>).
/// </summary>
public sealed class FrappeAuthClient(IHttpClientFactory httpClientFactory)
{
    // Mirrors the Frappe OAuth client provisioned by patch_20260625_register_desktop_oauth_client.
    // NB: use "localhost", NOT "accounting.localhost" — the latter only resolves INSIDE the
    // Docker container; from the Windows host it fails DNS ("No such host is known"). The bench
    // has a single site, so the dev server routes plain localhost:8002 to accounting.localhost.
    private const string Authority = "http://localhost:8002";
    private const string ClientId = "hfv5anoqsp";
    private const string RedirectUri = "http://localhost:53682/oauth/callback";
    private const string Scope = "openid all";

    private static string AuthorizeEndpoint => $"{Authority}/api/method/frappe.integrations.oauth2.authorize";
    private static string TokenEndpoint => $"{Authority}/api/method/frappe.integrations.oauth2.get_token";
    private static string UserInfoEndpoint => $"{Authority}/api/method/frappe.integrations.oauth2.openid_profile";
    private static string RevokeEndpoint => $"{Authority}/api/method/frappe.integrations.oauth2.revoke_token";

    /// <summary>The tokens + identity returned by a successful sign-in.</summary>
    public sealed record AuthResult(string AccessToken, string? RefreshToken, int ExpiresIn);

    /// <summary>Identity from Frappe's OpenID userinfo: the email and the user's Frappe roles
    /// (the SAME role strings the service's policies gate on).</summary>
    public sealed record UserInfo(string Email, IReadOnlyList<string> Roles);

    /// <summary>
    /// Runs the full interactive flow: open the browser to Frappe, wait for the loopback
    /// callback, exchange the code. Throws <see cref="OperationCanceledException"/> if the user
    /// closes the browser without finishing (the listener is cancelled), or an exception with a
    /// readable message on an OAuth error.
    /// </summary>
    public async Task<AuthResult> SignInAsync(CancellationToken cancellationToken = default)
    {
        var (verifier, challenge) = GeneratePkce();
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        var authorizeUrl =
            $"{AuthorizeEndpoint}?response_type=code&client_id={Uri.EscapeDataString(ClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}&scope={Uri.EscapeDataString(Scope)}" +
            $"&state={Uri.EscapeDataString(state)}" +
            $"&code_challenge={Uri.EscapeDataString(challenge)}&code_challenge_method=S256";

        var code = await CaptureCodeViaLoopbackAsync(authorizeUrl, state, cancellationToken);
        return await ExchangeCodeAsync(code, verifier, cancellationToken);
    }

    /// <summary>Starts the loopback listener, launches the browser, and resolves with the
    /// authorization code once Frappe redirects back. Validates the returned <c>state</c>.</summary>
    private static async Task<string> CaptureCodeViaLoopbackAsync(
        string authorizeUrl, string expectedState, CancellationToken cancellationToken)
    {
        using var listener = new HttpListener();
        // The prefix must end with '/'. RedirectUri's path is /oauth/callback.
        listener.Prefixes.Add("http://localhost:53682/oauth/callback/");
        // Frappe may post the code to the exact path without a trailing slash; register both.
        listener.Prefixes.Add("http://localhost:53682/");
        listener.Start();

        try
        {
            await Browser.Default.OpenAsync(authorizeUrl, BrowserLaunchMode.SystemPreferred);

            using var registration = cancellationToken.Register(listener.Stop);
            var context = await listener.GetContextAsync();

            var query = context.Request.QueryString;
            var error = query["error"];
            var code = query["code"];
            var returnedState = query["state"];

            await WriteBrowserResponseAsync(context.Response, error);

            if (!string.IsNullOrEmpty(error))
                throw new InvalidOperationException($"Frappe rejected the sign-in: {error}.");
            if (returnedState != expectedState)
                throw new InvalidOperationException("OAuth state mismatch — sign-in aborted for safety.");
            if (string.IsNullOrEmpty(code))
                throw new InvalidOperationException("Frappe returned no authorization code.");

            return code!;
        }
        catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            if (listener.IsListening) listener.Stop();
        }
    }

    private async Task<AuthResult> ExchangeCodeAsync(
        string code, string verifier, CancellationToken cancellationToken)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = verifier,
        });

        var http = httpClientFactory.CreateClient(nameof(FrappeAuthClient));
        using var response = await http.PostAsync(TokenEndpoint, form, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"Token exchange failed ({(int)response.StatusCode}): {body}");
        }

        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Token endpoint returned an empty body.");

        if (string.IsNullOrWhiteSpace(token.AccessToken))
            throw new InvalidOperationException("Token endpoint returned no access_token.");

        return new AuthResult(token.AccessToken!, token.RefreshToken, token.ExpiresIn);
    }

    /// <summary>Exchanges a refresh token for a fresh access token (the <c>refresh_token</c> grant),
    /// so a 1-hour access token expiring doesn't force the user to sign in again. Frappe may rotate
    /// the refresh token, so the caller should persist whichever one comes back. Returns null if the
    /// refresh token is itself rejected (expired/revoked) — the caller then forces re-login.</summary>
    public async Task<AuthResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = ClientId,
            // Frappe's refresh grant requires the scope to be echoed back.
            ["scope"] = Scope,
        });

        var http = httpClientFactory.CreateClient(nameof(FrappeAuthClient));
        using var response = await http.PostAsync(TokenEndpoint, form, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            AppLog.Warn($"token refresh rejected ({(int)response.StatusCode}) — forcing re-login");
            return null;   // refresh token expired/revoked → caller forces re-login
        }

        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: cancellationToken);
        if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            AppLog.Warn("token refresh returned no access_token — forcing re-login");
            return null;
        }

        // If Frappe didn't rotate the refresh token, keep the existing one.
        return new AuthResult(token.AccessToken!, token.RefreshToken ?? refreshToken, token.ExpiresIn);
    }

    /// <summary>Best-effort revocation of a token at logout. Failures are swallowed — the local
    /// session is cleared regardless, and the token expires on its own within the TTL.</summary>
    public async Task RevokeAsync(string token, CancellationToken cancellationToken = default)
    {
        try
        {
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = token,
                ["client_id"] = ClientId,
            });
            var http = httpClientFactory.CreateClient(nameof(FrappeAuthClient));
            using var _ = await http.PostAsync(RevokeEndpoint, form, cancellationToken);
        }
        catch (Exception ex)
        {
            // Logout must always succeed locally; revocation is opportunistic — but log it.
            AppLog.Error(ex, "revoking Frappe token at logout");
        }
    }

    /// <summary>Fetches the signed-in user's email + roles from Frappe's userinfo endpoint,
    /// authenticated with the access token. Used to populate the Session and the header chrome.</summary>
    public async Task<UserInfo> GetUserInfoAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var http = httpClientFactory.CreateClient(nameof(FrappeAuthClient));
        using var request = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
        request.Headers.Authorization = new("Bearer", accessToken);

        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var info = await response.Content.ReadFromJsonAsync<UserInfoResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Userinfo endpoint returned an empty body.");

        return new UserInfo(info.Email ?? info.Sub ?? "unknown", info.Roles ?? []);
    }

    /// <summary>Best-effort discovery of whether "Login with Google" is configured on Frappe
    /// (a Google Social Login Key with social login enabled). Returns false on any error so the
    /// UI simply falls back to the Frappe username/password path.</summary>
    public async Task<bool> IsGoogleAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Frappe exposes enabled social providers on the login context. The login page itself
            // is the most reliable signal: it renders a Google button only when configured.
            var http = httpClientFactory.CreateClient(nameof(FrappeAuthClient));
            var html = await http.GetStringAsync($"{Authority}/login", cancellationToken);
            return html.Contains("login_via_google", StringComparison.OrdinalIgnoreCase)
                || html.Contains("Login with Google", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Google-provider discovery failed (assuming unavailable): {ex.Message}");
            return false;
        }
    }

    // ── PKCE helpers (RFC 7636, S256) ──────────────────────────────────────────────────────

    private static (string verifier, string challenge) GeneratePkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task WriteBrowserResponseAsync(HttpListenerResponse response, string? error)
    {
        var html = error is null
            ? "<html><body style='font-family:sans-serif;text-align:center;padding-top:80px'>" +
              "<h2>Signed in to CvSU AIS</h2><p>You can close this tab and return to the app.</p></body></html>"
            : "<html><body style='font-family:sans-serif;text-align:center;padding-top:80px'>" +
              $"<h2>Sign-in failed</h2><p>{WebUtility.HtmlEncode(error)}</p></body></html>";
        var buffer = Encoding.UTF8.GetBytes(html);
        response.ContentType = "text/html";
        response.ContentLength64 = buffer.Length;
        await response.OutputStream.WriteAsync(buffer);
        response.Close();
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
        [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
        [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    }

    private sealed class UserInfoResponse
    {
        [JsonPropertyName("email")] public string? Email { get; set; }
        [JsonPropertyName("sub")] public string? Sub { get; set; }
        [JsonPropertyName("roles")] public List<string>? Roles { get; set; }
    }
}
