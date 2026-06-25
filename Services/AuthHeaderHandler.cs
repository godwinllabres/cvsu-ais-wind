using System.Net;
using System.Net.Http.Headers;

namespace CvSU.Ais.Desktop.Services;

/// <summary>Attaches the caller's identity to every API request from the in-memory
/// <see cref="Session"/>, and — in SSO token mode — transparently refreshes an expired access
/// token on a 401 and retries once. In dev mode it sends the <c>X-User</c> / <c>X-Roles</c>
/// headers; in token mode it sends <c>Authorization: Bearer</c>. The service's auth scheme is
/// chosen by its own config switch, so both header styles are safe to support client-side.</summary>
public sealed class AuthHeaderHandler(Session session, FrappeAuthClient auth) : DelegatingHandler
{
    // Serialize refreshes so a burst of 401s triggers exactly one token refresh, not N.
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Apply(request);
        var response = await base.SendAsync(request, cancellationToken);

        // Token mode only: on a 401, try a single silent refresh + retry.
        if (response.StatusCode == HttpStatusCode.Unauthorized
            && session.IsTokenMode
            && !string.IsNullOrEmpty(session.RefreshToken))
        {
            response.Dispose();
            if (await TryRefreshAsync(cancellationToken))
            {
                using var retry = await CloneAsync(request, cancellationToken);
                Apply(retry);
                return await base.SendAsync(retry, cancellationToken);
            }
            // Refresh failed → the session is dead; tell the app to return to login.
            session.NotifyExpired();
            return await base.SendAsync(await CloneAsync(request, cancellationToken), cancellationToken);
        }

        return response;
    }

    private void Apply(HttpRequestMessage request)
    {
        request.Headers.Remove("X-User");
        request.Headers.Remove("X-Roles");
        request.Headers.Authorization = null;

        if (session.IsTokenMode)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        }
        else
        {
            request.Headers.Add("X-User", session.User);
            request.Headers.Add("X-Roles", string.Join(",", session.Roles));
        }
    }

    /// <summary>One refresh at a time. If another request already refreshed while we waited, the
    /// current token differs from the one we 401'd on — accept that and retry without refreshing.</summary>
    private async Task<bool> TryRefreshAsync(CancellationToken cancellationToken)
    {
        var before = session.AccessToken;
        await RefreshLock.WaitAsync(cancellationToken);
        try
        {
            if (session.AccessToken != before)
                return true;   // someone else refreshed; just retry with the new token

            var refresh = session.RefreshToken;
            if (string.IsNullOrEmpty(refresh)) return false;

            var result = await auth.RefreshAsync(refresh, cancellationToken);
            if (result is null) return false;

            await session.UpdateTokensAsync(result.AccessToken, result.RefreshToken);
            return true;
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    /// <summary>A request can only be sent once, so a retry needs a fresh copy (method, URI, body).</summary>
    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage source, CancellationToken ct)
    {
        var clone = new HttpRequestMessage(source.Method, source.RequestUri) { Version = source.Version };
        foreach (var header in source.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

        if (source.Content is not null)
        {
            var bytes = await source.Content.ReadAsByteArrayAsync(ct);
            clone.Content = new ByteArrayContent(bytes);
            foreach (var header in source.Content.Headers)
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        return clone;
    }
}
