using System.Text.Json.Serialization;

namespace Dla.Agent.Reports;

/// <summary>One platform on the daily dashboard: all its time today (feed, search and navigation included) and its content counts.</summary>
public sealed record DashboardPlatform(string Platform, double TotalSeconds, IReadOnlyDictionary<string, int> Content);

/// <summary>
/// What the daily dashboard shows for one local calendar day. It is cut out of a one-day <see cref="ActivityReport"/>, so it uses exactly the
/// report rules (overlapping events counted once, content counted by content_count, landing pages not counted as content). It holds no event
/// rows, ids, addresses or sessions, but it DOES hold page titles and site names in two places: <see cref="Links"/> (the top video titles of
/// each of the four platforms, top 10 each) and <see cref="Sites"/> (the other sites, top 100, with quick visits marked). Both are exactly the
/// day report's <see cref="ActivityReport.Links"/> and <see cref="ActivityReport.Sites"/> (see ReportGenerator for the rules), so "quick" here
/// means under 5 minutes today. They go only to the local UI over the loopback link and are never synced to the cloud.
/// Content keys: instagram reels; youtube shorts and videos; tiktok videos; facebook reels.
/// </summary>
public sealed record DashboardToday(DateOnly Date, double TotalSeconds, IReadOnlyList<DashboardPlatform> Platforms, double OtherPlatformsSeconds,
    IReadOnlyList<PlatformLinks> Links, SiteList Sites,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActivityBreakdown? Activity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Dla.Agent.Gaps.TrackingGap>? TrackingGaps = null)
{
    public DashboardPlatform Platform(string name) => Platforms.First(p => string.Equals(p.Platform, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Cuts the dashboard out of a one-day report. The report is the single place where time and counts are calculated.</summary>
    public static DashboardToday From(ActivityReport day)
    {
        int Count(string platform, string activityType) => day.ContentStat(platform, activityType).Count;

        var content = new Dictionary<string, IReadOnlyDictionary<string, int>>
        {
            ["instagram"] = new Dictionary<string, int> { ["reels"] = Count("instagram", "reel") },
            ["youtube"] = new Dictionary<string, int> { ["shorts"] = Count("youtube", "short_video"), ["videos"] = Count("youtube", "video") },
            ["tiktok"] = new Dictionary<string, int> { ["videos"] = Count("tiktok", "short_video") },
            ["facebook"] = new Dictionary<string, int> { ["reels"] = Count("facebook", "reel") },
        };

        var platforms = day.Platforms.Select(p => new DashboardPlatform(p.Platform, p.Seconds, content[p.Platform])).ToList();
        return new DashboardToday(day.FirstDay, day.TotalSeconds, platforms, day.OtherPlatformsSeconds, day.Links, day.Sites, day.Activity, day.TrackingGaps);
    }
}
