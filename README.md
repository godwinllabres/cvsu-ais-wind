# CvSU AIS — Desktop client (.NET MAUI)

A **.NET MAUI desktop client** for the CvSU AIS — a native Windows (WinUI) desktop app
for processing disbursement vouchers: browse and **encode** DVs, open one, and drive its
workflow (submit-to-accounting, approve, approve-for-payment, post, release, close,
return-to-clerk). It is the third surface of the rebuild, alongside the ASP.NET Core API
(`cvsu-ais-service`) and the Blazor web client (`cvsu-ais-web`).

> **Read [`AGENTS.md`](AGENTS.md) before changing code here.** It is the source of truth for
> the presentation-only contract, the offline model, and the web-parity roadmap.

> **Desktop, not mobile.** This builds and runs as a Windows desktop application
> (MAUI's WinUI head). The same code targets macOS via Mac Catalyst (the other desktop
> head) when built on a Mac. Phone heads (Android/iOS) are intentionally not enabled.

> **Look & navigation match the web.** A shared top app-bar (`Controls/AppHeader`) mirrors
> `cvsu-ais-web`: brand + horizontal nav (Disbursement Vouchers / Budget / Reports) + the
> connectivity pill + the "Acting as" identity, on the web's slate/blue palette. Top-level
> areas are reached from the header (absolute `//main`, `//main/budget`, `//main/reports`);
> add new areas there, not as page-local buttons.

## Stack & design

- **.NET 10 MAUI** (WinUI desktop head), MVVM with **CommunityToolkit.Mvvm**
  (partial-property `[ObservableProperty]` for AOT-correct WinUI codegen).
- Opens at a desktop window size (1100×800, min 800×600) — see `App.CreateWindow`.
- Typed **`AisApiClient`** over `HttpClient` (TAP: `…Async` + `CancellationToken`),
  with a `DelegatingHandler` that injects the dev `X-User` / `X-Roles` headers.
- **Shared contracts:** references `CvSU.Ais.Contracts` from `cvsu-ais-service` by
  relative path (read-only) — the same DTOs/enums the API serialises, so there is no
  client/server drift. Keep the two repos checked out as **siblings** under one parent.
- **Presentation only** (mirrors the web's rule): every transition round-trips to the
  API; the server enforces role, Segregation of Duties, certifications and guards. A
  shown button the acting identity may not use simply yields a 403/422, surfaced in the
  error banner.

## Offline model (read [`AGENTS.md §3`](AGENTS.md) for the full rules)

Offline support is deliberately narrow because this is the *approver* surface:

- **Reads are cached** (`LocalCache`, dependency-free JSON). Online fetches write through to
  the cache; offline serves the last copy with a "last synced N min ago" badge. The cache is
  **display-only** — never authoritative for workflow state.
- **An online/offline pill** in the header reflects connectivity (`IConnectivityService` over
  the built-in `Connectivity`).
- **Writes are online-only and never queued.** Approvals/transitions/payment are
  audit-anchored: COA needs the action timestamp to reflect real consent, not a replay. Write
  buttons are **disabled** offline. Creates are non-idempotent and the service has no dedup, so
  they also stay online-only until the server adds an idempotency key (then an outbox +
  `SyncEngine` can queue *encoder* writes only). The outbox is designed but inert today.

## HTTP convention

**GET for reads, POST for every manipulation — no PUT / PATCH / DELETE** (see `AGENTS.md §2.4`).
All writes here are already POST (create, the 7 transitions, payment). The one consequence:
the server's DV edit endpoint is `PUT`, so **DV edit can't be added until the service exposes a
POST edit endpoint**.

## Web parity

Keep this client aligned with `cvsu-ais-web`. Implemented: connectivity + read cache, editable
"Acting as" identity, **DV create**, **DV edit** (Draft, via the service's POST edit sibling),
**DV payment recording**, **Reports** and **Budget Registry** (appropriation / allotment /
obligation). Roadmap (see `AGENTS.md §5`): a **certification UI** (the service moved certs into
a separate per-officer `certify` action), then the server-idempotency + outbox work.

## Build & run

Prerequisites: **.NET SDK 10** + the **`maui` workload** (`dotnet workload install maui`).

```bash
dotnet build                                          # Windows desktop target
dotnet build -t:Run -f net10.0-windows10.0.19041.0    # launch the desktop app
```

Start `cvsu-ais-service` first; the client calls `http://localhost:8090/`
(see `MauiProgram.ApiBaseUrl`). Use the **Acting as** identity to satisfy SoD between
steps (approver ≠ encoder, head ≠ approving accountant).

> **Targets:** only the **Windows desktop** head is enabled in `<TargetFrameworks>`
> (this dev machine has no Mac for Mac Catalyst). The app code (XAML + MVVM + the shared
> API client) is platform-agnostic — add `net10.0-maccatalyst` when building on a Mac.

## Structure

```
Services/
  Session.cs                — editable dev "acting as" identity (X-User/X-Roles), Preferences-persisted
  AuthHeaderHandler.cs      — injects the dev auth headers on every request
  IConnectivityService.cs   — online/offline abstraction (+ transport-failure reconciliation)
  ConnectivityService.cs    — wraps the built-in MAUI Connectivity (no new dependency)
  LocalCache.cs             — dependency-free JSON read cache (display-only)
  RelativeTime.cs           — "last synced N min ago" formatting
  AisApiClient.cs           — typed API; cache-through reads (CachedResult), online-only writes,
                              DV create, ApiException(code)
Controls/
  AppHeader.xaml            — shared top app-bar (brand + nav + connectivity pill + identity), web-aligned
ViewModels/
  AppHeaderViewModel.cs     — singleton chrome VM: identity + connectivity + top-level navigation
  DvListViewModel.cs        — DV list: fetch + in-memory search/status filter + client-side pagination
  DvDetailViewModel.cs      — loads a DV; workflow commands per status; buttons disabled offline
  DvWorkspaceViewModel.cs   — master-detail host: selection drives the detail pane; connectivity
                              pill; editable identity; reconnect refresh
  DvFormViewModel.cs        — DV encode form, create + edit modes (binds shared DvCreateRequest); online-only
  ReportsViewModel.cs       — RAOD/RBUD, RAPAL, Trial Balance for a fiscal year (parallel, cached)
  BudgetViewModel.cs        — appropriations (cached) + allotment / obligation writes (online-only)
  RoleToggle.cs             — one role checkbox in the "Acting as" editor
Views/
  DvWorkspacePage.xaml      — two-pane layout: list (left, + pill/identity editor) + detail (right)
  DvFormPage.xaml           — DV encode/edit form (pushed routes "new" / "edit")
  ReportsPage.xaml          — COA financial registries (pushed route)
  BudgetPage.xaml           — appropriation → allotment → obligation (pushed route)
AppShell.xaml(.cs)          — shell route (dvs) → workspace; registers new / edit / reports / budget routes
MauiProgram.cs              — DI: Session, connectivity, cache, typed HttpClient + handler, pages + VMs
```
