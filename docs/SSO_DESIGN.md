# Desktop SSO — Login with Google through Frappe

**Status:** DESIGN (approved shape, not yet implemented)
**Date:** 2026-06-25
**Decision:** *Frappe issues, the service trusts.* Frappe is the single source of
identity **and** roles. Google proves *who you are*; Frappe decides *what you may do*
(the AIS roles we hardened — see ais-template auth audit). The desktop never talks to
Google directly and never invents roles.

---

## 1. Why this shape

The desktop talks to the **ASP.NET service** (`localhost:8090`), not to Frappe. Yet we
want Frappe to own identity + roles. So the trust chain is three-party:

```
 Google (IdP)  ──proves email──►  Frappe (authority: users + AIS roles + OAuth2 server)
                                        │  issues an opaque access_token (scope "openid all")
                                        ▼
 Desktop (MAUI)  ──Bearer token──►  ASP.NET service  ──introspects token──►  Frappe
                                        │                                      returns {active, email, roles}
                                        ▼
                                   builds ClaimsPrincipal (Name=email, Role=each Frappe role)
                                   → existing [Authorize] policies + SoD guards work unchanged
```

This keeps the role-name unification intact: the roles in the introspection response are
real Frappe `Role.name` strings (`AIS Accounting Approver`, …), which is exactly what the
service's policies now gate on after the unification pass.

## 2. What already exists (no build required)

Frappe v15 ships a complete OAuth2 / OpenID provider. Verified on this bench:

| Capability | Endpoint / artifact |
|---|---|
| Google "Social Login" (Frappe ↔ Google) | **Social Login Key** doctype; redirect `/.../oauth2_logins.login_via_google` |
| Authorization Code + **PKCE** (S256) | `/api/method/frappe.integrations.oauth2.authorize` |
| Token exchange | `/api/method/frappe.integrations.oauth2.get_token` |
| **Token introspection (returns `roles`)** | `/api/method/frappe.integrations.oauth2.introspect_token` |
| UserInfo (returns `roles`) | `/api/method/frappe.integrations.oauth2.openid_profile` |
| Discovery | `/.well-known/openid-configuration` |
| OAuth Client registration precedent | `patch_20260520_register_mcp_oauth_client.py` |

**Critical constraint:** the `access_token` is an **opaque random string**, and the
`id_token` is **HS256**-signed with the client secret — there is **no JWKS**. Therefore
the service **cannot** use `AddJwtBearer` self-validation. In the three-party model the
service MUST validate every token by calling Frappe's **introspection** endpoint
(cache the positive result briefly to avoid a round-trip per request).

## 3. The three changes (one per repo)

### 3A. Frappe (ais-template) — register the desktop OAuth Client + enable Google

**DONE (Step 1).** Patch `patch_20260625_register_desktop_oauth_client.py` registers a
**public** PKCE client (mirrors the MCP one). Verified on `accounting.localhost`:

- `app_name`: `CvSU AIS Desktop`
- **`client_id`: `hfv5anoqsp`**  *(public; security rests on PKCE, not the secret)*
- `grant_type`: Authorization Code, `response_type`: Code
- `scopes`: `openid all`
- `redirect_uris`: `http://localhost:53682/oauth/callback` (default) **and**
  `cvsuaisdesktop://oauth/callback` — desktop picks one; the other is harmless.
- `skip_authorization`: 0 (always prompt consent)
- Issuer (from `/.well-known/openid-configuration`): `http://accounting.localhost:8002`,
  `id_token` alg **HS256** → confirms the opaque-token / introspection design.

Browser smoke test (authorize URL):
```
http://accounting.localhost:8002/api/method/frappe.integrations.oauth2.authorize
  ?client_id=hfv5anoqsp&response_type=code&scope=openid%20all
  &redirect_uri=http://localhost:53682/oauth/callback
  &code_challenge=<S256(verifier)>&code_challenge_method=S256
```

Still TODO (admin runbook, not code): the **Social Login Key** record for Google.

Plus a **Social Login Key** record for Google (admin enters Client ID/Secret from Google
Cloud Console; the redirect URI registered at Google is Frappe's
`/api/method/frappe.integrations.oauth2_logins.login_via_google`). This is admin config,
documented as a runbook — not code.

### 3B. ASP.NET service — replace the dev header with a Frappe-introspection scheme

**DONE (Step 2).** `FrappeIntrospectionAuthenticationHandler` (scheme `"Frappe"`) +
`FrappeAuthOptions` added. Both the `Frappe` and `DevHeader` schemes are registered; the
DEFAULT is chosen by `FrappeAuth:Enabled` in `appsettings` (false ⇒ DevHeader, so Postman/
offline-dev/tests are unchanged — verified: 65 domain + 22 integration tests green). When
enabled it reads `Authorization: Bearer`, POSTs to Frappe's `introspect_token`, and emits
the SAME `ClaimTypes.Name`(email)+`ClaimTypes.Role`(per Frappe role) claims the dev handler
did — so controllers, policies, and the domain `TransitionContext` are untouched. Positive
introspections cached `FrappeAuth:CacheSeconds` (default 60s). No new NuGet (uses the Web
SDK's `IHttpClientFactory` + `IMemoryCache`). Config seeded with client_id `hfv5anoqsp`.

- The handler:
  1. reads `Authorization: Bearer <token>`,
  2. POSTs it to Frappe's `introspect_token`,
  3. if `active == true`, builds a `ClaimsPrincipal` with
     `ClaimTypes.Name = email` and one `ClaimTypes.Role` per entry in `roles`,
  4. caches the positive introspection for ~60s (token TTL is 1h) to bound latency.
- **Config** (`appsettings`): `FrappeAuth:Authority`, `:ClientId`, `:IntrospectEndpoint`.
- **Unchanged:** every controller (`User.Identity?.Name`, `ClaimTypes.Role`) and every
  `[Authorize(Policy=…)]` + the domain `TransitionContext` — they are claim-based, so the
  new handler is a drop-in. The role-name unification is what makes the Frappe role
  strings line up with the policies.
- **Keep DevHeader for local dev** behind an environment switch (don't delete it — the
  Postman collection and offline desktop dev still use it). Production/`Staging` uses the
  Frappe scheme; `Development` may keep DevHeader.

### 3C. Desktop (MAUI) — real login + `SecureStorage` **DONE (Step 3)**

`FrappeAuthClient` runs the Authorization-Code + PKCE flow; `LoginViewModel` drives it;
`Session` is token-backed; `AuthHeaderHandler` sends the Bearer. Build verified 0/0.

- **Not `WebAuthenticator`** — on the unpackaged WinUI head (`WindowsPackageType=None`)
  WebAuthenticator's app-protocol callback isn't supported. Instead `FrappeAuthClient` uses
  the RFC 8252 native-app pattern: a transient `HttpListener` on
  `http://localhost:53682/oauth/callback` (the loopback redirect_uri registered on the
  Frappe client), with `Browser.Default.OpenAsync` launching the system browser to Frappe's
  `authorize` endpoint. PKCE S256, `state` validated.
- **User authenticates on Frappe's page** — Frappe username/password, or "Login with Google"
  when configured. Both desktop buttons open the same authorize URL; the user picks how.
- **Token** exchanged at `get_token`, stored via `SecureStorage` (key `frappe.access_token`).
  Identity (email + roles) read from Frappe's `openid_profile` userinfo endpoint.
- **`Session`** now has token mode (real token + Frappe roles) and dev mode (editable
  `X-User`/`X-Roles`, kept for offline UI work via the "Continue in dev mode" button).
  `Session.AllRoles` updated to the authoritative Frappe role names.
- **`AuthHeaderHandler`** sends `Authorization: Bearer` in token mode, falls back to
  `X-User`/`X-Roles` in dev mode (the service's own `FrappeAuth:Enabled` switch decides
  which it honors).
- **`GoogleAvailable`** discovered on appearing (`IsGoogleAvailableAsync` probes Frappe's
  `/login`); the Google button shows only when a Social Login Key is configured.

**Token lifecycle DONE.** Refresh + revoke are wired:
- `FrappeAuthClient.RefreshAsync` (refresh_token grant) and `RevokeAsync` (best-effort).
- `Session` persists both tokens in SecureStorage (`frappe.access_token` /
  `frappe.refresh_token`); `UpdateTokensAsync` stores rotated tokens silently.
- `AuthHeaderHandler` retries once on a 401: a single serialized refresh (a `SemaphoreSlim`
  collapses a burst of 401s into one refresh), then replays the cloned request. If the
  refresh token is itself rejected, `Session.NotifyExpired()` fires and the app returns to
  the login screen (`AppHeaderViewModel` subscribes to `Session.Expired`).
- Logout revokes the token at Frappe before clearing SecureStorage.

## 4. Sequencing (each step independently testable)

1. **Frappe patch** registers the desktop OAuth Client (read `client_id` from console).
   *Test:* hit `authorize` in a browser, complete consent, exchange a token, introspect it
   — confirm `roles` come back.
2. **Service** Frappe-introspection scheme behind a config switch; keep DevHeader for dev.
   *Test:* existing integration tests stay on DevHeader; add one test that a Bearer token
   introspected as a given role passes/fails the right policy (mock the introspection HTTP).
3. **Desktop** `WebAuthenticator` login + token storage + Bearer header; retire the
   "Acting as" editor. *Test:* manual end-to-end against the running service + Frappe.
4. **Google Social Login Key** runbook (admin enters Google credentials) — gated on a real
   Google Cloud project; until then, Frappe username/password login still issues the same
   token, so steps 1–3 are testable without Google.

## 5. Open items to confirm before coding

- **Exact MAUI WinUI redirect URI** that `WebAuthenticator` registers on Windows (decides
  the `redirect_uris` value in the Frappe patch).
- **Frappe base URL the desktop reaches** — `http://localhost:8002` in-container vs the
  Cloudflare hostname `accounting.icto.godwincreates.net`. The OAuth `issuer`/redirects
  must match whatever the browser and the service both use.
- **2FA interaction**: privileged roles now require 2FA. Frappe's OAuth `authorize` flow
  runs through the normal login, so 2FA is enforced there — good — but confirm the OTP
  step renders in the `WebAuthenticator` browser (it should, it's server-rendered).

## 6. Security notes

- Public client + **PKCE** is the correct OAuth pattern for a desktop app (no secret can
  be kept in a shipped binary).
- Token is opaque ⇒ **introspection is mandatory**; do not attempt local JWT validation.
- Introspection returns roles bound **at issuance**; a role change takes effect within the
  token TTL (1h). Acceptable; document it.
- Keep the `Administrator`/`System Manager` SoD escape hatch keyed on the **role** claim
  (already hardened in the service) — a Google login that happens to be named
  "Administrator" gets no bypass.
