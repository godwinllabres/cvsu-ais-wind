using System.Text.Json;
using System.Text.Json.Serialization;

namespace CvSU.Ais.Desktop.Services;

/// <summary>A cached read plus when it was fetched, for "last synced N min ago" staleness.</summary>
public sealed record CacheEntry<T>(T Value, DateTimeOffset FetchedAtUtc);

/// <summary>
/// A dependency-free local read cache: one JSON file per key under the app-data directory.
/// It lets the client browse the last-fetched reads while offline.
///
/// IMPORTANT: this cache is DISPLAY-ONLY. It is never authoritative for workflow/approval
/// state — the server (cvsu-ais-service) is the source of truth. Writes are never served or
/// satisfied from here; see <see cref="AisApiClient"/> and AGENTS.md (offline scope).
///
/// SQLite (sqlite-net-pcl) is the planned upgrade if/when relational querying is needed
/// (e.g. filtering reports/budget by fiscal year) — deferred to avoid a new dependency and
/// the Native-AOT reflection-mapping caveat. JSON blobs are sufficient for whole-list reads.
/// </summary>
public sealed class LocalCache
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _dir = Path.Combine(FileSystem.AppDataDirectory, "read-cache");

    public async Task SaveAsync<T>(string key, T value, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_dir);
        var entry = new CacheEntry<T>(value, DateTimeOffset.UtcNow);
        await using var stream = File.Create(PathFor(key));
        await JsonSerializer.SerializeAsync(stream, entry, Json, cancellationToken);
    }

    public async Task<CacheEntry<T>?> LoadAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<CacheEntry<T>>(stream, Json, cancellationToken);
        }
        catch (Exception ex)
        {
            // A partial/corrupt cache file is treated as a cold miss, not an error — but log it.
            AppLog.Error(ex, $"reading cache key '{key}'");
            return null;
        }
    }

    private string PathFor(string key) => Path.Combine(_dir, SafeName(key) + ".json");

    private static string SafeName(string key) =>
        new([.. key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')]);
}
