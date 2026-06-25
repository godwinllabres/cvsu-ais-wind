using System.Text.Json;
using CvSU.Ais.Contracts;

namespace CvSU.Ais.Desktop.Services;

/// <summary>
/// Offline outbox for collections. When the server is unreachable, a receipt the cashier captured
/// at the window is persisted here (one JSON file per pending receipt) with its real
/// <c>ReceivedAtUtc</c> and a client-generated idempotency key. On reconnect, <see cref="SyncAsync"/>
/// replays each queued request through the idempotency-keyed endpoint — so a receipt syncs exactly
/// once even if a replay races, and the server assigns the official gapless OR number at sync time.
///
/// This is the deliberate offline carve-out for collections (cash physically changed hands, so the
/// captured timestamp is audit-correct) — distinct from approvals, which are never queued.
/// </summary>
public sealed class ReceiptOutbox
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir = Path.Combine(FileSystem.AppDataDirectory, "receipt-outbox");
    private readonly AisApiClient _api;
    private readonly IConnectivityService _connectivity;

    public ReceiptOutbox(AisApiClient api, IConnectivityService connectivity)
    {
        _api = api;
        _connectivity = connectivity;
    }

    /// <summary>Persist a pending receipt to the outbox (called when a live POST can't go through).</summary>
    public async Task EnqueueAsync(RecordReceiptRequest request, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, SafeName(request.IdempotencyKey) + ".json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(request, Json), ct);
    }

    /// <summary>The receipts still waiting to sync (for the "Pending Sync" inbox tab).</summary>
    public IReadOnlyList<RecordReceiptRequest> Pending()
    {
        if (!Directory.Exists(_dir)) return [];
        var items = new List<RecordReceiptRequest>();
        foreach (var file in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var req = JsonSerializer.Deserialize<RecordReceiptRequest>(File.ReadAllText(file), Json);
                if (req is not null) items.Add(req);
            }
            catch (Exception ex) { AppLog.Error(ex, $"reading outbox file {Path.GetFileName(file)}"); }
        }
        return items;
    }

    public int PendingCount() => Directory.Exists(_dir) ? Directory.GetFiles(_dir, "*.json").Length : 0;

    /// <summary>Replay every queued receipt, oldest first. Each success removes its file; a failure
    /// stops the run (we'll retry next trigger) so ordering and retry stay simple. Returns how many
    /// synced. Safe to call repeatedly — the idempotency key makes replays non-duplicating.</summary>
    public async Task<int> SyncAsync(CancellationToken ct = default)
    {
        if (!_connectivity.IsOnline || !Directory.Exists(_dir)) return 0;

        var synced = 0;
        var files = Directory.GetFiles(_dir, "*.json").OrderBy(File.GetCreationTimeUtc).ToList();
        foreach (var file in files)
        {
            RecordReceiptRequest? req;
            try { req = JsonSerializer.Deserialize<RecordReceiptRequest>(await File.ReadAllTextAsync(file, ct), Json); }
            catch (Exception ex) { AppLog.Error(ex, $"parsing outbox {Path.GetFileName(file)}"); continue; }
            if (req is null) { File.Delete(file); continue; }

            try
            {
                await _api.RecordReceiptAsync(req, ct);   // idempotent: a prior partial send won't double-record
                File.Delete(file);
                synced++;
            }
            catch (ApiException ex) when (ex.HttpStatus is 0)
            {
                AppLog.Warn($"Outbox sync paused — still offline ({ex.Code}).");
                break;   // transport down again; retry on next trigger
            }
            catch (Exception ex)
            {
                // A non-transport failure (e.g. 4xx) won't fix itself by retrying — log and drop the
                // poison item so it can't block the queue forever.
                AppLog.Error(ex, $"dropping un-syncable outbox receipt {req.IdempotencyKey}");
                File.Delete(file);
            }
        }
        return synced;
    }

    private static string SafeName(string key) =>
        new([.. key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')]);
}
