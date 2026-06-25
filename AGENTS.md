# AGENTS.md — CvSU AIS Desktop client (.NET MAUI) · agent instructions

> **Read this entire file before writing any code in this repo.**
>
> The default failure mode of an LLM in this repo is to treat the desktop client as a
> place to *own* logic — to re-implement a validation rule "so the UX is snappier", or to
> queue an approval offline "like a real mobile app". **Both corrupt the system.** This
> client is a thin presentation surface over the ASP.NET Core API (`cvsu-ais-service`); the
> server is the only source of truth, and some actions must never go offline. This document
> is the antidote.
>
> It is the .NET/MAUI sibling of the Frappe app's `AGENTS.md` and inherits its house rules
> (presentation-only SPAs, the idempotency contract, one-framework discipline). Where that
> file says "Frappe primitive", read "API endpoint + shared contract".

---

## 1. What this app is

`cvsu-ais-desktop` is the **third surface** of the AIS rebuild, a native **Windows desktop**
app (.NET MAUI, WinUI head). It sits beside:

| Surface | Repo | Role |
|---|---|---|
| API (source of truth) | `cvsu-ais-service` | ASP.NET Core + EF + Postgres. Owns every rule, the DV state machine, SoD, GL/budget posting. |
| Web client | `cvsu-ais-web` | Blazor WASM presentation layer. |
| **Desktop client** | **`cvsu-ais-desktop`** | **MAUI presentation layer (this repo).** |

- **Shared contracts.** DTOs and enums come from `CvSU.Ais.Contracts` via a relative
  `ProjectReference` (read-only). The same types the API serialises — so client and server
  cannot drift. Keep the three repos checked out as **siblings** under one parent.
  Note the enum namespaces: `DvWorkflowStatus`, `DvType`, `DvPaymentMethod` are in
  `CvSU.Ais.Domain.Disbursement`; `ExpenseClass` in `CvSU.Ais.Domain.Funds`. The DTOs
  (`DvStateView`, `DvDetailView`, `DvCreateRequest`, …) are in `CvSU.Ais.Contracts`.
- **Stack (fixed).** .NET 10 MAUI (WinUI desktop head only on this machine), MVVM with
  **CommunityToolkit.Mvvm** (partial-property `[ObservableProperty]` — field-based codegen
  trips `MVVMTK0045` on WinUI). One typed `AisApiClient` over `HttpClient` (TAP). Dev header
  auth (`X-User` / `X-Roles`) injected by `AuthHeaderHandler`.
- **Layout.** A two-pane master-detail `DvWorkspacePage` (list left, detail right) + a
  pushed `DvNewPage` for encoding. No second framework, no second SPA pattern.

---

## 2. The non-negotiables (load-bearing)

### 2.1 Presentation-only. The server is the source of truth.
Every workflow transition (submit, return-to-clerk, approve, approve-for-payment, post,
release, close), every create/edit, every payment **round-trips to the API**. The server
re-checks role, Segregation of Duties, certifications, ceilings, and guards. The client
renders what comes back and surfaces the RFC-7807 `code` in the error banner.

### 2.2 Never re-implement a business rule client-side.
If a server error (`403` / `417`/`422` / a `frappe.throw`-equivalent) **could** fire on a
value, the client must round-trip to learn that. Client-side hints are fine; client-side
**gates** are not. A shown button the acting identity may not use is *expected* to yield a
`403`/`422` — surface it, don't pre-block it with a duplicated rule.

**Why:** duplicated rules drift. If the client validates SoD and the server's check later
changes, the client either blocks data the server accepts or accepts data the server
rejects. The controller is the audit-trail-anchored authority; the client is replaceable.

### 2.3 The cache is display-only.
The local read cache (`LocalCache`) is for offline *browsing*. It is **never** authoritative
for workflow/approval state. A cached DV detail shown offline must not be actionable — write
buttons are disabled offline (see §3).

### 2.4 GET and POST only — no PUT / PATCH / DELETE.
This client uses **GET for reads and POST for every manipulation** (create, transitions,
payment). Do not call `PUT`/`PATCH`/`DELETE`, even if the server exposes one.

**Consequence (resolved):** the service originally exposed edit only as `PUT
api/disbursement-vouchers/{name}`. A **POST sibling** `POST .../{name}/edit` was added to the
service (delegates to the same handler, same Draft-only guard + edit policy), and the desktop
edit form uses it. Every write here is now POST (create, edit, the 7 transitions, payment) —
keep it that way; do not reach for PUT/PATCH/DELETE even if a future endpoint offers one.

### 2.5 Verbose error logging — log every error, never swallow.
Every error path MUST flow through **`AppLog`** ([`Services/AppLog.cs`](Services/AppLog.cs)),
the app-wide static logger. It is verbose by design and fans out to **both** the debugger
Output window and a **rolling file** under `AppDataDirectory/logs/desktop-YYYYMMDD.log`, so a
failure is diagnosable after the fact — not only while a debugger is attached.

**The rule:** there is **no silent `catch`**. Every `catch` block calls `AppLog.Error(ex,
"<operation>")` before it does anything else (set an `Error` message, fall back to cache,
return a default, etc.). This includes catches that *intentionally* recover — a corrupt cache
file, a best-effort token revoke, a provider-discovery probe: recover as before, but **log
first**. `AppLog` itself never throws, so adding it is always safe.

```csharp
// ✅ RIGHT — recover AND log
catch (Exception ex)
{
    AppLog.Error(ex, "loading DV detail");   // [CallerMemberName] records the method automatically
    Error = ex.Message;
}

// ❌ WRONG — silent swallow (this is the bug the logging rule exists to prevent)
catch { return null; }
```

Use `AppLog.Error(ex, op)` for handled exceptions, `AppLog.Error(message)` when there is no
exception object, and `AppLog.Warn/.Info/.Debug` for non-error signal. The caller method name
is captured automatically via `[CallerMemberName]`, so the `operation` label only needs to say
*what* was attempted, not *where*. A startup net (`AppDomain.UnhandledException` +
`TaskScheduler.UnobservedTaskException`, wired in `MauiProgram`) logs anything that escapes.
**Minimum log level is `Trace`** — keep it verbose; do not raise it to suppress noise.

---

## 3. The offline model — read this before touching anything offline

Offline is **deliberately narrow**, because this is the *approver* surface and an approval is
an irreversible, audit-anchored consent event.

### 3.1 The approver-offline prohibition (HARD CONSTRAINT — do not relax)
**Approver/treasury actions are ONLINE-ONLY and must NEVER be queued offline:**
`submit`, `return-to-clerk`, `approve`, `approve-for-payment`, `post`, `release`, `close`,
and **payment recording**.

**Why (this is COA audit policy, ported from the Frappe app's MOB-04):** COA requires the
approval timestamp to reflect **when the approver actually consented**, not when a queued
mutation later replayed. Offline approvals risk stale-data decisions. Enabling them would
require a **dual-timestamp audit trail** (decision time vs transmission time) that the service
does not have. Until that exists, these stay online-only. The UI **disables** these buttons
offline with a "you are offline" notice — it never silently drops or queues them. `post` and
`release` additionally write irreversible GL/budget ledger entries.

### 3.2 The idempotency reality (verified): the service has NO dedup mechanism
A full-repo audit of `cvsu-ais-service` found **no** idempotency-key / dedup infrastructure
(no `_run_idempotent` equivalent, no idempotency header/param, no dedup table). Consequence:

- The **create** writes — `POST api/disbursement-vouchers`, `POST api/appropriations`,
  `POST .../allotments`, `POST .../obligations` — are **not idempotent** (each mints a fresh
  gapless number and inserts a row). A replayed create **duplicates** the record. They are
  **unsafe to offline-queue** and stay online-only until the server adds idempotency.
- The **workflow transitions** are *naturally* idempotent (the state machine rejects a
  re-fire before any ledger write) — but they stay online-only on the §3.1 policy grounds
  regardless.
- Because this client is **GET/POST-only** (§2.4) it does not use the server's naturally
  idempotent `PUT` edit. So there is **no offline-safe encoder write today**: a future POST
  create/edit must gain server-side idempotency (OFL-S1) before anything can be queued. Until
  then the outbox stays empty and all writes are online-only.

### 3.3 What is implemented today (increment 1) vs deferred
**Shipped:** connectivity service + online/offline pill; a dependency-free JSON read cache
(`LocalCache`) with read-through (online fetch+cache, offline serve-from-cache + stale badge);
write buttons disabled offline; editable "Acting as" identity (Preferences-persisted);
DV create (online-only). **Zero writes are queued.**

**Designed but NOT activated:** the SQLite outbox + `SyncEngine`. Do not build write-queueing
until the server ships idempotency (OFL-S1 below). When you do, the outbox row carries a
**client-generated idempotency key reused unchanged on the inline attempt and every replay**;
the server dedups it (mirror the Frappe `_run_idempotent` contract). Until then the outbox
stays empty.

### 3.4 Connectivity
Use `IConnectivityService` (wraps the built-in `Microsoft.Maui.Networking.Connectivity` — **no
new dependency**). `NetworkAccess.Internet` = online. A transport failure on a live call
latches soft-offline (the OS status can lag a real socket drop); a later success or a
connectivity change clears it.

---

## 4. Don't do this / Use this instead

| ❌ Don't | ✅ Use instead | Why |
|---|---|---|
| Queue an `approve`/`post`/`release`/`payment` while offline | Disable the button offline; require a connection | COA timestamp integrity (§3.1) |
| Offline-queue `POST` create writes "with a retry" | Keep creates online-only until server idempotency (OFL-S1) lands | Non-idempotent — replay duplicates the DV/appropriation (§3.2) |
| Call `PUT` / `PATCH` / `DELETE` (e.g. the server's `PUT` edit) | **GET** for reads, **POST** for every manipulation (§2.4) | House convention for this client; edit needs a server POST endpoint first |
| Re-implement SoD / certification / ceiling / amount checks in a VM | Send the request; show the server's `403/417/422` | No rule drift (§2.2) |
| Read a value off the cache and act on it offline | Cache is display-only; round-trip before any write | §2.3 |
| Add `sqlite-net-pcl`, a sync library, Refit, MediatR, … without asking | Built-ins first (`Connectivity`, `Preferences`, `FileSystem`, `HttpClient`); justify any dep in the PR | Dependency discipline (§6) |
| `[ObservableProperty]` on a **field** | `[ObservableProperty] public partial T Prop { get; set; }` | Field form trips `MVVMTK0045` on WinUI/AOT |
| Hardcode a user id / email | Drive identity from `Session` (`X-User`/`X-Roles` via `AuthHeaderHandler`) | Dev auth stands in for an IdP |
| `fetch`/`HttpClient` to a URL you invented | Call a documented endpoint through `AisApiClient` | Only 20 real endpoints exist; see §5 |
| Swallow an `ApiException` | Surface `{message} ({code})` in the banner | Honest reporting |
| Add a second page that re-lists/edits DVs in parallel | One workspace, one create page — extend them | One source of truth per surface |

---

## 5. Web parity — the standing rule

**Keep the desktop aligned with `cvsu-ais-web`, always.** When the web client gains a feature
or the API gains an endpoint, the desktop should follow (unless a documented offline/policy
constraint says otherwise). The 20 real API endpoints are the menu — do not invent others.

Parity roadmap (status as of this increment). Each item is desktop-only unless marked SERVER.

| ID | Feature | Status | Offline class |
|---|---|---|---|
| OFL-1 | Connectivity service + online/offline pill | ✅ done | n/a |
| OFL-2 | JSON read cache + read-through (DV list/detail) | ✅ done (lite; SQLite deferred) | reads cached |
| PAR-1 | Editable "Acting as" identity + Preferences persistence | ✅ done | no API call |
| PAR-2 | DV create (New DV) | ✅ done | **online-only** |
| PAR-3 | DV edit / re-encode (Draft only) — `POST .../{name}/edit` | ✅ done | a POST edit sibling was added to the service; client uses it (GET/POST-only) |
| PAR-4 | DV payment recording — `POST .../{name}/payment` | ✅ done | **online-only** (Cashier cash-release class) |
| PAR-5 | Reports (RAOD/RBUD, RAPAL, Trial Balance) — 3 GETs | ✅ done | reads cached; `report:view` role → 403 in banner |
| PAR-6 | Budget Registry (Appropriation/Allotment/Obligation) | ✅ done | appropriations cached (GET); appropriation/allotment/obligation **writes online-only** (non-idempotent) |
| CERT-1 | DV certify action (`POST .../{name}/certify`) | ✅ done | each pending cert shows a **Certify** button while the DV is pre-approval (Draft/IA/Submitted); POSTs `DvCertifyRequest`, returns the refreshed detail. Online-only; the server enforces the responsible role (403 → banner if the acting identity lacks it). The desktop can now drive a DV end-to-end: create → certify → route → approve → … → release. |
| UX-1 | Web-aligned shell + DV-detail parity: top app-bar (brand + nav + pill + identity), slate/blue palette, colored status pills, card-based DV detail | ✅ done | mirrors `cvsu-ais-web`. `Controls/AppHeader` + singleton `AppHeaderViewModel`; nav via absolute `//main`, `//main/budget`, `//main/reports`. Palette in `Resources/Styles/Colors.xaml` (Primary=`#1971C2`). `Converters/StatusToColorConverter` (`StatusColor` resource) → status pills. DV detail = General / UACS / Certifications / Payment / Audit-Trail cards (`CertLine`/`TrailLine` projections on the detail VM). New top-level areas go in the header, not page-local buttons. |
| UX-2 | Active-nav highlight + DV-list filter & pagination | ✅ done | header nav highlights the current area (`AppHeaderViewModel.CurrentArea` + per-area Bg/Text colors; each top-level page sets it in `OnAppearing` via an injected singleton). DV list: in-memory **search** (name / control no) + **status** filter + **client-side pagination** (25/page, Prev/Next, page info) in `DvListViewModel` (the API returns the full list, no server paging). Filtering is presentation-only — no server gate. |
| OFL-S1 | **SERVER**: add idempotency key + dedup to the 4 create writes | ❌ todo (other repo) | prerequisite for any queued create |
| OFL-3 | Activate SQLite outbox + `SyncEngine` for encoder writes only | ❌ blocked on OFL-S1 | encoder POST writes only, after server idempotency lands |

Note: `GET api/disbursement-vouchers` and `/{name}` are role-less (any authenticated user);
`GET api/appropriations` and the three `GET api/reports/*` are role-gated — so the
403-in-banner handling for the budget/reports surfaces is load-bearing, not optional.

---

## 6. MVVM / TAP / dependency conventions

- **MVVM only**, CommunityToolkit. Partial-property `[ObservableProperty]`, `[RelayCommand]`.
  Async commands auto-disable their bound button while running — don't hand-roll an `IsBusy`
  gate just to disable a button.
- **TAP everywhere.** Every `AisApiClient` call is `…Async` and takes a `CancellationToken`.
  Reads return `CachedResult<T>` (`Value`, `FromCache`, `FetchedAtUtc`). Writes go through the
  online-only guard.
- **One HTTP path.** `AisApiClient` is the only way to reach the API. `AuthHeaderHandler` is the
  only place that injects identity headers.
- **Dependency discipline.** The stack is fixed. Prefer MAUI built-ins. `Connectivity`,
  `Preferences`, `FileSystem`, `System.Text.Json` cover the current offline layer with **zero**
  new packages. `sqlite-net-pcl` is the *planned* upgrade for relational cache querying
  (reports/budget) — it is a real new dependency with a Native-AOT reflection-mapping caveat;
  **ask + justify in the PR**, validate under Release/trim, prefer source-gen mapping.
- **Targets.** Only `net10.0-windows10.0.19041.0` is enabled (no Mac/phone SDKs here). The code
  is platform-agnostic — add `net10.0-maccatalyst` etc. when those SDKs/Mac are present.

---

## 7. Build & run

`dotnet` is installed at `C:\Program Files\dotnet` but not on the default shell PATH. Prefix it:

```powershell
$env:Path = "C:\Program Files\dotnet;$env:Path"
dotnet build -f net10.0-windows10.0.19041.0                 # Windows desktop target
dotnet build -t:Run -f net10.0-windows10.0.19041.0          # launch (API must be up on :8090)
```

- **Build prereqs:** `dotnet workload install maui` once.
- **File-lock gotcha:** the running app (or a leftover `dotnet.exe` host) holds the output DLLs;
  rebuilds fail with `MSB3021`/`MSB3027` until it is killed —
  `Get-Process CvSU.Ais.Desktop | Stop-Process -Force`, then rebuild.
- **API base:** `MauiProgram.ApiBaseUrl` = `http://localhost:8090/`. Start `cvsu-ais-service`
  first. Use the **Acting as** editor to satisfy SoD between steps (approver ≠ encoder, head ≠
  approving accountant).
- **Concurrency:** another agent edits `cvsu-ais-service` / `cvsu-ais-web`. This repo only
  *consumes* the API and *references* `CvSU.Ais.Contracts` read-only — never edit the service or
  add EF migrations from here. Pin the contract; gate OFL-3 behind a verified server
  `idempotency_key` parameter.

---

## 8. Things you should refuse to do

- **Queue any approval/transition/payment offline.** Non-negotiable (§3.1).
- **Offline-queue a non-idempotent create** before the server has dedup (§3.2).
- **Re-implement a server business rule** on the client (§2.2).
- **Treat cached data as authoritative** for a write decision (§2.3).
- **Add a second UI framework or a competing HTTP/state library.** One framework, one bundle,
  one `AisApiClient`.
- **Fork or redefine a contract type** locally instead of using `CvSU.Ais.Contracts`.
- **Invent an endpoint.** If the data isn't behind one of the 20 real endpoints, the feature
  needs a server change first (coordinate — it's another repo).
- **Write a silent `catch`.** Every catch logs via `AppLog` first (§2.5). A bare `catch { }`
  or a catch that recovers without logging is a defect, not a style choice.

## 9. When to ask before coding

- Adding **any** third-party NuGet package (especially `sqlite-net-pcl`).
- Anything that would put a write in an **offline queue** — confirm the server idempotency
  prerequisite (OFL-S1) shipped and the action is encoder-class, not approver-class.
- A new surface/page beyond the parity roadmap — justify audience, why vanilla MVVM is
  insufficient, and confirm no business logic leaks client-side.
- Changing the dev auth scheme or the identity-header injection point.

---

## Closing principle

The desktop client is a **window onto the server, not a second brain.** It may cache what the
server already said so you can read it offline, and it may collect encoder input — but every
decision, every rule, and above all every approval is the server's to make, with a timestamp
that tells the truth. When in doubt, round-trip and report what came back.
