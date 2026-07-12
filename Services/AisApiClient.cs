using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CvSU.Ais.Contracts;
using CvSU.Ais.Domain.Disbursement;

namespace CvSU.Ais.Desktop.Services;

/// <summary>A typed API failure carrying the server's RFC-7807 code (e.g.
/// <c>sod.violation</c>, <c>workflow.unauthorized</c>) so the UI can show why.</summary>
public sealed class ApiException(int httpStatus, string? code, string message) : Exception(message)
{
    public int HttpStatus { get; } = httpStatus;
    public string? Code { get; } = code;
}

/// <summary>A read result plus whether it was served from the offline cache and when it was
/// last fetched (for a staleness badge). <see cref="FromCache"/> is false on a fresh fetch.</summary>
public sealed record CachedResult<T>(T Value, bool FromCache, DateTimeOffset? FetchedAtUtc);

/// <summary>
/// Typed client over the AIS API. Follows TAP: every call is a <see cref="Task"/>-returning
/// <c>…Async</c> method that propagates a <see cref="CancellationToken"/>. DTOs come from the
/// shared <c>CvSU.Ais.Contracts</c> project — the same definitions the API serialises, so there
/// is no client/server drift.
///
/// Reads are CACHE-THROUGH: online they fetch + cache; offline (or on transport failure) they
/// serve the last cached copy flagged <see cref="CachedResult{T}.FromCache"/>. Writes are
/// ONLINE-ONLY and never queued — approvals/transitions are audit-anchored consent events whose
/// timestamp must reflect real consent, not a later replay (see AGENTS.md, offline scope).
/// </summary>
public sealed class AisApiClient(HttpClient http, LocalCache cache, IConnectivityService connectivity)
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    // ---- Reads (cache-through) -------------------------------------------------------------

    public Task<CachedResult<List<DvStateView>>> ListDvsAsync(CancellationToken cancellationToken = default) =>
        CachedGetAsync<List<DvStateView>>("api/disbursement-vouchers", "dv-list", cancellationToken);

    public Task<CachedResult<DvDetailView>> GetDvAsync(string name, CancellationToken cancellationToken = default) =>
        CachedGetAsync<DvDetailView>(
            $"api/disbursement-vouchers/{Uri.EscapeDataString(name)}", $"dv-detail-{name}", cancellationToken);

    // ---- Writes (online-only; the server records when the action actually happened) --------

    /// <summary>Fire a workflow transition (approve / approve-for-payment / return-to-clerk /
    /// submit / post / release / close). The server enforces role + SoD + guards.</summary>
    public Task<DvStateView> TransitionAsync(string name, string action, CancellationToken cancellationToken = default) =>
        SendWriteAsync<DvStateView>(
            ct => http.PostAsync($"api/disbursement-vouchers/{Uri.EscapeDataString(name)}/{action}", content: null, ct),
            "This workflow action", cancellationToken);

    /// <summary>Encode (create) a Draft DV. The encoder identity is taken from the X-User header
    /// server-side, never from the body. ONLINE-ONLY: the endpoint is not idempotent (it mints a
    /// fresh gapless DV number per call) and the service has no dedup — a replay would duplicate.</summary>
    public Task<DvStateView> CreateDvAsync(DvCreateRequest request, CancellationToken cancellationToken = default) =>
        SendWriteAsync<DvStateView>(
            ct => http.PostAsJsonAsync("api/disbursement-vouchers", request, Json, ct),
            "Creating a disbursement voucher", cancellationToken);

    /// <summary>Record the payment instrument (method + cheque/ADA/transfer reference). The
    /// reference is enforced unique per method across all DVs server-side. ONLINE-ONLY: a
    /// cash-release action in the same audit class as approvals.</summary>
    public Task<DvStateView> RecordPaymentAsync(string name, DvPaymentRequest request, CancellationToken cancellationToken = default) =>
        SendWriteAsync<DvStateView>(
            ct => http.PostAsJsonAsync($"api/disbursement-vouchers/{Uri.EscapeDataString(name)}/payment", request, Json, ct),
            "Recording a payment", cancellationToken);

    /// <summary>Re-encode a Draft DV. This client is GET/POST-only (§2.4), so it calls the
    /// server's POST edit sibling — not PUT. Draft-only state-guarded server-side.</summary>
    public Task<DvDetailView> UpdateDvAsync(string name, DvCreateRequest request, CancellationToken cancellationToken = default) =>
        SendWriteAsync<DvDetailView>(
            ct => http.PostAsJsonAsync($"api/disbursement-vouchers/{Uri.EscapeDataString(name)}/edit", request, Json, ct),
            "Saving disbursement voucher changes", cancellationToken);

    /// <summary>Record a certification, asserted by the acting officer. ONLINE-ONLY (audit-anchored:
    /// the certify timestamp must reflect real consent). The server rejects a caller who lacks the
    /// role responsible for the certification, surfaced as a 403 in the banner.</summary>
    public Task<DvDetailView> CertifyAsync(string name, Certification certification, CancellationToken cancellationToken = default) =>
        SendWriteAsync<DvDetailView>(
            ct => http.PostAsJsonAsync($"api/disbursement-vouchers/{Uri.EscapeDataString(name)}/certify",
                new DvCertifyRequest { Certification = certification }, Json, ct),
            "Recording a certification", cancellationToken);

    // ---- Budget registry (GET cacheable; POST writes online-only, non-idempotent) ----------

    public Task<CachedResult<List<AppropriationView>>> ListAppropriationsAsync(CancellationToken cancellationToken = default) =>
        CachedGetAsync<List<AppropriationView>>("api/appropriations", "appropriations", cancellationToken);

    public Task<AppropriationView> CreateAppropriationAsync(AppropriationCreateRequest request, CancellationToken cancellationToken = default) =>
        SendWriteAsync<AppropriationView>(
            ct => http.PostAsJsonAsync("api/appropriations", request, Json, ct),
            "Creating an appropriation", cancellationToken);

    public Task<AllotmentView> AllotAsync(string appropriationId, decimal amount, CancellationToken cancellationToken = default) =>
        SendWriteAsync<AllotmentView>(
            ct => http.PostAsJsonAsync(
                $"api/appropriations/{Uri.EscapeDataString(appropriationId)}/allotments", new AmountRequest(amount), Json, ct),
            "Recording an allotment", cancellationToken);

    public Task<ObligationView> ObligateAsync(string allotmentId, decimal amount, CancellationToken cancellationToken = default) =>
        SendWriteAsync<ObligationView>(
            ct => http.PostAsJsonAsync(
                $"api/allotments/{Uri.EscapeDataString(allotmentId)}/obligations", new AmountRequest(amount), Json, ct),
            "Recording an obligation", cancellationToken);

    // ---- Collections / Official Receipts (offline-resilient) -------------------------------

    /// <summary>List issued receipts (cache-through, browsable offline).</summary>
    public Task<CachedResult<List<ReceiptView>>> ListReceiptsAsync(CancellationToken cancellationToken = default) =>
        CachedGetAsync<List<ReceiptView>>("api/official-receipts", "receipts", cancellationToken);

    /// <summary>Record a collection. ONLINE path: posts and returns the issued receipt with its
    /// server-assigned gapless OR number. The endpoint is idempotency-keyed, so unlike other
    /// writes this one is SAFE to replay — the offline outbox reuses the same key on reconnect.</summary>
    public Task<ReceiptView> RecordReceiptAsync(RecordReceiptRequest request, CancellationToken cancellationToken = default) =>
        SendWriteAsync<ReceiptView>(
            ct => http.PostAsJsonAsync("api/official-receipts", request, Json, ct),
            "Recording a collection", cancellationToken);

    // ---- Reports (cache-through reads; role-gated server-side: report:view) ----------------

    public Task<CachedResult<BudgetRegistryReport>> GetBudgetRegistryAsync(int fiscalYear, CancellationToken cancellationToken = default) =>
        CachedGetAsync<BudgetRegistryReport>(
            $"api/reports/budget-registry?fiscalYear={fiscalYear}", $"report-budget-{fiscalYear}", cancellationToken);

    public Task<CachedResult<AppropriationAllotmentReport>> GetRapalAsync(int fiscalYear, CancellationToken cancellationToken = default) =>
        CachedGetAsync<AppropriationAllotmentReport>(
            $"api/reports/rapal?fiscalYear={fiscalYear}", $"report-rapal-{fiscalYear}", cancellationToken);

    public Task<CachedResult<TrialBalanceReport>> GetTrialBalanceAsync(int fiscalYear, CancellationToken cancellationToken = default) =>
        CachedGetAsync<TrialBalanceReport>(
            $"api/reports/trial-balance?fiscalYear={fiscalYear}", $"report-trial-{fiscalYear}", cancellationToken);

    public Task<CachedResult<FinancialStatementsReport>> GetFinancialStatementsAsync(int fiscalYear, CancellationToken cancellationToken = default) =>
        CachedGetAsync<FinancialStatementsReport>(
            $"api/reports/financial-statements?fiscalYear={fiscalYear}", $"report-fs-{fiscalYear}", cancellationToken);

    public Task<CachedResult<RevenueReport>> GetRevenueAsync(int fiscalYear, CancellationToken cancellationToken = default) =>
        CachedGetAsync<RevenueReport>(
            $"api/reports/revenue?fiscalYear={fiscalYear}", $"report-revenue-{fiscalYear}", cancellationToken);

    public Task<CachedResult<MonthlyDisbursementReport>> GetMonthlyDisbursementsAsync(int fiscalYear, CancellationToken cancellationToken = default) =>
        CachedGetAsync<MonthlyDisbursementReport>(
            $"api/reports/monthly-disbursements?fiscalYear={fiscalYear}", $"report-far4-{fiscalYear}", cancellationToken);

    // ---- Plumbing --------------------------------------------------------------------------

    private async Task<CachedResult<T>> CachedGetAsync<T>(string path, string cacheKey, CancellationToken ct)
    {
        if (connectivity.IsOnline)
        {
            try
            {
                using var res = await http.GetAsync(path, ct);
                var value = await HandleAsync<T>(res, ct);
                connectivity.NoteTransportSuccess();
                await cache.SaveAsync(cacheKey, value, ct);
                return new CachedResult<T>(value, FromCache: false, DateTimeOffset.UtcNow);
            }
            catch (HttpRequestException ex)
            {
                AppLog.Error(ex, $"GET {path} (falling back to cache)");
                connectivity.NoteTransportFailure();           // fall through to cache
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                AppLog.Error(ex, $"GET {path} timed out (falling back to cache)");
                connectivity.NoteTransportFailure();           // timeout, not a user cancel
            }
        }

        var cached = await cache.LoadAsync<T>(cacheKey, ct);
        if (cached is not null)
            return new CachedResult<T>(cached.Value, FromCache: true, cached.FetchedAtUtc);

        throw new ApiException(0, "offline.no_cache",
            "You are offline and this has not been loaded before. Reconnect to fetch it.");
    }

    private async Task<T> SendWriteAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, string what, CancellationToken ct)
    {
        if (!connectivity.IsOnline)
            throw new ApiException(0, "offline.write_blocked",
                $"{what} requires a connection. Writes are never queued offline — " +
                "the server records when the action actually happened.");
        try
        {
            using var res = await send(ct);
            connectivity.NoteTransportSuccess();
            return await HandleAsync<T>(res, ct);
        }
        catch (HttpRequestException ex)
        {
            AppLog.Error(ex, $"write: {what}");
            connectivity.NoteTransportFailure();
            throw new ApiException(0, "offline.unreachable",
                "The server is unreachable right now. Try again when you are back online.");
        }
    }

    private static async Task<T> HandleAsync<T>(HttpResponseMessage res, CancellationToken cancellationToken)
    {
        if (!res.IsSuccessStatusCode)
        {
            string? code = null;
            var title = res.ReasonPhrase ?? "Request failed";
            try
            {
                var problem = await res.Content.ReadFromJsonAsync<Problem>(Json, cancellationToken);
                if (problem is not null) { code = problem.Code; title = problem.Title ?? title; }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"non-JSON error body on {(int)res.StatusCode} from {res.RequestMessage?.RequestUri}: {ex.Message}");
            }
            AppLog.Error($"API {(int)res.StatusCode} {code ?? "-"} :: {title} ({res.RequestMessage?.Method} {res.RequestMessage?.RequestUri})");
            throw new ApiException((int)res.StatusCode, code, title);
        }

        return (await res.Content.ReadFromJsonAsync<T>(Json, cancellationToken))!;
    }

    /// <summary>The slim RFC-7807 shape this client parses for display (the server emits
    /// ASP.NET ProblemDetails with a stable <c>code</c> extension).</summary>
    private sealed class Problem
    {
        public string? Title { get; set; }
        public string? Code { get; set; }
    }
}
