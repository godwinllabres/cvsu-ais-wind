namespace CvSU.Ais.Desktop.Services;

/// <summary>
/// Warms the local read cache in the background immediately after the user is authenticated
/// (either token restored on restart or fresh sign-in). All six report endpoints for the
/// current fiscal year are fetched in parallel so the Reports page loads from cache instantly.
///
/// Failures are swallowed: if the API is unreachable the cache stays cold and the pages
/// degrade to their normal offline behaviour. Call <see cref="PrimeCacheAsync"/> and discard
/// the returned Task — it is intentionally fire-and-forget.
/// </summary>
public sealed class AppStartupService(AisApiClient api)
{
    public Task PrimeCacheAsync()
    {
        var year = DateTime.UtcNow.Year;
        return Task.WhenAll(
            Swallow(api.GetBudgetRegistryAsync(year)),
            Swallow(api.GetRapalAsync(year)),
            Swallow(api.GetTrialBalanceAsync(year)),
            Swallow(api.GetFinancialStatementsAsync(year)),
            Swallow(api.GetRevenueAsync(year)),
            Swallow(api.GetMonthlyDisbursementsAsync(year)),
            Swallow(api.ListDvsAsync()),
            Swallow(api.ListReceiptsAsync()),
            Swallow(api.ListAppropriationsAsync()));
    }

    private static async Task Swallow<T>(Task<CachedResult<T>> task)
    {
        try { await task; }
        catch (Exception ex) { AppLog.Warn($"cache prime skipped: {ex.Message}"); }
    }
}
