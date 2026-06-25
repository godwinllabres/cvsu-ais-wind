namespace CvSU.Ais.Desktop.Services;

/// <summary>Compact "how long ago" formatting for the cache-staleness badge.</summary>
public static class RelativeTime
{
    public static string Format(DateTimeOffset? whenUtc)
    {
        if (whenUtc is null) return "never";
        var span = DateTimeOffset.UtcNow - whenUtc.Value;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        return whenUtc.Value.ToLocalTime().ToString("MMM d, HH:mm");
    }
}
