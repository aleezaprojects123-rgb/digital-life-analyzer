using Dla.Agent.Activity.Model;
using Dla.Agent.Storage;

namespace Dla.Agent.Reports;

/// <summary>
/// Builds weekly and monthly reports from stored browser events. Nothing is stored: every number is calculated from the events, and the
/// events are only read.
///
/// THE RULES
///  1. Time comes from <see cref="UnifiedTimeline"/> (the union of events), cut at the period edges, so overlapping events never count a
///     moment twice and an event that crosses midnight or a month end is split between the two days or periods.
///  2. Platform total = all time credited to that platform (home, feed, search, landing pages, watching). Content watching time = the part
///     of it spent on an actual piece of content: an event of the content activity type that was counted as new content, or whose stored
///     address points at one item (/reel/*, /shorts/*, /watch, /@user/video/*). A landing page such as /reel or /reels has the same
///     activity type but no item, so it stays in the platform total only. Content time is inside the platform total, never added to it.
///  3. Content count = the sum of content_count of the events that START inside the period. A continuation of the same content has
///     content_count 0, so it adds time but no count.
///  4. Platforms outside the four supported ones are counted in the total and in OtherPlatformsSeconds, so the parts add up.
///
/// THE TWO BREAKDOWNS (ActivityReport.Links and ActivityReport.Sites). They are cut from the same time as everything above, so they never
/// add time of their own, and they are the only parts of a report that hold page titles or site names. Only on the loopback link; never synced.
///  5. Links = the top items of each of the four platforms, by tab title. Seconds come from the same segments as the content time (one
///     moment counts once, cut at the period edges, landing pages excluded) and are grouped by platform, content kind and cleaned title.
///     Visits = the sum of content_count of the events that START in the period (rule 3), so they add up to the Content counts. Per platform,
///     listed items + Untitled + NotListed = the platform's content seconds and counts. Only the top MaxItemsPerPlatform (10) items per
///     platform are listed, the rest are summed in NotListed. Facebook never lists items (the extension keeps no title there): all of it is Untitled.
///  6. Title cleaning (LinkTitles.Clean): whitespace is collapsed, a leading "(3) " notification counter is removed, a title that is only the
///     platform's own name (a page that has not loaded its video yet) is Untitled, and a title is cut to 120 characters. Letter case is kept.
///     A missing, blank or generic title is Untitled; it is never shown as an item.
///  7. Sites = time on pages whose platform is NOT one of the four, grouped by domain (lower case). Listed sites + NotListed = OtherPlatformsSeconds
///     exactly (NotListed also holds time on pages with no domain). At most MaxSites (100) are listed, biggest first; a site is a quick visit when
///     its TOTAL time in the report's period is strictly under QuickVisitSeconds (300). The quick-visit totals cover every site, listed or not.
///  8. KNOWN LIMITS. The title is the tab title, which can lag behind a video the tab has just moved to, so a short slice of time may be credited to
///     the previous title after a tab switch. The stored address masks video ids, so two different videos with the same title are one item.
///     A private or unlisted video's title is a normal title and is shown. Time zones, midnight and month ends work as for the rest of the report.
/// </summary>
public sealed class ReportGenerator
{
    public static readonly IReadOnlyList<string> Platforms = ["instagram", "youtube", "tiktok", "facebook"];

    /// <summary>The content kinds that are reported: (platform, activity_type). Each is counted by content_count and timed by activity_type.</summary>
    public static readonly IReadOnlyList<(string Platform, string ActivityType)> ContentKinds =
    [
        ("instagram", "reel"),
        ("youtube", "short_video"),
        ("youtube", "video"),
        ("tiktok", "short_video"),
        ("facebook", "reel"),
    ];

    /// <summary>How many items each platform lists (and each website domain lists). The rest are summed in that platform's NotListed.</summary>
    public const int MaxItemsPerPlatform = 50;

    /// <summary>How many sites the site list holds. The rest are summed in NotListed.</summary>
    public const int MaxSites = 100;

    /// <summary>Maximum number of individual activity period rows returned to the UI per report.</summary>
    public const int MaxActivityPeriods = 100;

    /// <summary>A site whose total time in the report's period is below this many seconds is a quick visit (5 minutes).</summary>
    public const int QuickVisitSeconds = 300;

    /// <summary>Platforms whose items are never listed: the extension keeps no title there, so everything goes to Untitled.</summary>
    private static readonly IReadOnlySet<string> NoItemPlatforms = new HashSet<string>(StringComparer.Ordinal) { "facebook" };

    private readonly SqliteEventStore? _store;
    private readonly TimeZoneInfo _zone;
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>The newest tracking gaps a report holds.</summary>
    public const int MaxTrackingGaps = 100;

    private readonly Dla.Agent.Gaps.TrackingGapStore? _gaps;

    public ReportGenerator(SqliteEventStore? store = null, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, Dla.Agent.Gaps.TrackingGapStore? gaps = null)
    {
        _gaps = gaps;
        _store = store;
        _zone = zone ?? TimeZoneInfo.Local;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The current local date in the report's time zone. This is the only thing that makes a report "current".</summary>
    public DateOnly Today => LocalDate(_clock(), _zone);

    public ActivityReport GetWeeklyReport(DateOnly startDate) => Generate(ReportPeriod.Week(startDate, _zone));

    public ActivityReport GetMonthlyReport(int year, int month) => Generate(ReportPeriod.Month(year, month, _zone));

    /// <summary>Today (local date) as a one-day report: the source of the daily dashboard.</summary>
    public ActivityReport GetTodayReport() => Generate(ReportPeriod.Day(Today, _zone));

    /// <summary>The Monday-to-Sunday week that contains today. Its status is InProgress.</summary>
    public ActivityReport GetCurrentWeeklyReport() => Generate(ReportPeriod.WeekContaining(Today, _zone));

    /// <summary>The Monday-to-Sunday week before the current one. Its status is Completed.</summary>
    public ActivityReport GetPreviousWeeklyReport() => Generate(ReportPeriod.WeekContaining(Today.AddDays(-7), _zone));

    /// <summary>The calendar month that contains today. Its status is InProgress.</summary>
    public ActivityReport GetCurrentMonthlyReport() => GetMonthlyReport(Today.Year, Today.Month);

    /// <summary>The calendar month before the current one (December of last year in January). Its status is Completed.</summary>
    public ActivityReport GetPreviousMonthlyReport()
    {
        var previous = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-1);
        return GetMonthlyReport(previous.Year, previous.Month);
    }

    public ActivityReport Generate(ReportPeriod period)
    {
        if (_store is null) throw new InvalidOperationException("No event store was given; use Build with event lines instead.");
        // From is one millisecond early so an event of zero length at the very start of the period is still read.
        var events = _store.Read(new EventQuery(From: period.Start.AddMilliseconds(-1), To: period.End));
        var activityPeriods = _store.ReadActivityPeriods(period.Start, period.End);
        var report = Build(period, events, Today, activityPeriods);
        return _gaps is null ? report : report with { TrackingGaps = GapsIn(period) };
    }

    /// <summary>"Tracking was off from X to Y", cut to the period. A gap that is still open keeps End = null while the period has not ended.</summary>
    private IReadOnlyList<Dla.Agent.Gaps.TrackingGap> GapsIn(ReportPeriod period)
    {
        var now = _clock();
        return _gaps!.Read(period.Start, period.End)
            .Select(g => g with
            {
                Start = g.Start < period.Start ? period.Start : g.Start,
                End = g.End is { } end ? (end > period.End ? period.End : end) : (now > period.End ? period.End : null),
            })
            .TakeLast(MaxTrackingGaps)
            .ToList();
    }

    private static DateOnly LocalDate(DateTimeOffset moment, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, zone).DateTime);

    /// <summary>
    /// The calculation itself, from event lines in the stored shape. Pure: the same events, period and local date always give the same report.
    /// <paramref name="today"/> only sets <see cref="ActivityReport.Status"/>; when it is left out, the PC's current date in the period's time zone is used.
    /// Optional <paramref name="activityPeriods"/> builds <see cref="ActivityReport.Activity"/> separately from website totals and cards.
    /// </summary>
    public static ActivityReport Build(
        ReportPeriod period,
        IEnumerable<string> eventLines,
        DateOnly? today = null,
        IEnumerable<ActivityPeriod>? activityPeriods = null)
    {
        var timeline = UnifiedTimeline.FromJson(eventLines);
        long from = period.Start.ToUnixTimeMilliseconds(), to = period.End.ToUnixTimeMilliseconds();

        var platformSeconds = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var contentSeconds = new Dictionary<(string, string), double>();
        var itemSeconds = new Dictionary<(string Platform, string ActivityType, string Title), double>();   // Title "" = untitled
        var itemBestUrl = new Dictionary<(string Platform, string ActivityType, string Title), (string? Url, double Seconds)>();
        var siteSeconds = new Dictionary<string, double>(StringComparer.Ordinal);
        var webTitleSeconds = new Dictionary<(string Domain, string Title), double>();
        var webTitleBestUrl = new Dictionary<(string Domain, string Title), (string? Url, double Seconds)>();
        double noDomainSeconds = 0, total = 0;

        foreach (var segment in timeline.Segments)
        {
            var seconds = Overlap(segment.StartMs, segment.EndMs, from, to) / 1000.0;
            if (seconds <= 0) continue;
            var primary = timeline.Find(segment.PrimaryEventId)!;
            var platform = (primary.Platform ?? "").ToLowerInvariant();
            total += seconds;
            platformSeconds[platform] = platformSeconds.GetValueOrDefault(platform) + seconds;

            // Sites: only the time that is NOT one of the four platforms, so the platform cards and the sites add up to the total.
            if (!Platforms.Contains(platform))
            {
                var domain = (primary.Domain ?? "").Trim().ToLowerInvariant();
                if (domain.Length == 0) noDomainSeconds += seconds;
                else
                {
                    siteSeconds[domain] = siteSeconds.GetValueOrDefault(domain) + seconds;
                    // Track website page titles for the links section
                    var webTitle = LinkTitles.Clean(primary.Title, domain);
                    if (webTitle.Length > 0)
                    {
                        webTitleSeconds[(domain, webTitle)] = webTitleSeconds.GetValueOrDefault((domain, webTitle)) + seconds;
                        // Best URL: pick the URL from the event with the most seconds for each (domain, title) group
                        var candidateWebUrl = IsSafeUrl(primary.Url) ? primary.Url : null;
                        if (!webTitleBestUrl.TryGetValue((domain, webTitle), out var webExisting) || seconds > webExisting.Seconds)
                            webTitleBestUrl[(domain, webTitle)] = (candidateWebUrl, seconds);
                    }
                }
            }

            if (!IsActualContent(primary)) continue;
            var key = (platform, primary.ActivityType ?? "");
            contentSeconds[key] = contentSeconds.GetValueOrDefault(key) + seconds;
            if (IsContentKind(platform, key.Item2))
            {
                var itemKey = (platform, key.Item2, ItemTitle(platform, primary.Title, primary.Url, key.Item2));
                itemSeconds[itemKey] = itemSeconds.GetValueOrDefault(itemKey) + seconds;
                // Best URL: pick the URL from the event with the most seconds for each title group
                var candidateUrl = IsSafeUrl(primary.Url) ? primary.Url : null;
                if (!itemBestUrl.TryGetValue(itemKey, out var existing) || seconds > existing.Seconds)
                    itemBestUrl[itemKey] = (candidateUrl, seconds);
            }
        }

        // Visits use the report's own counting rule (events that START inside the period, summed content_count), so they add up to Content counts.
        var itemVisits = new Dictionary<(string Platform, string ActivityType, string Title), int>();
        var webTitleVisits = new Dictionary<(string Domain, string Title), int>();
        foreach (var e in timeline.Entries)
        {
            if (e.StartMs < from || e.StartMs >= to) continue;
            var platform = (e.Platform ?? "").ToLowerInvariant();
            if (IsContentKind(platform, e.ActivityType ?? ""))
            {
                if (e.ContentCount > 0)
                {
                    var itemKey = (platform, e.ActivityType!, ItemTitle(platform, e.Title, e.Url, e.ActivityType!));
                    itemVisits[itemKey] = itemVisits.GetValueOrDefault(itemKey) + e.ContentCount;
                    if (!itemBestUrl.ContainsKey(itemKey) && IsSafeUrl(e.Url))
                        itemBestUrl[itemKey] = (e.Url, 0);
                }
            }
            else if (!Platforms.Contains(platform))
            {
                var webDomain = (e.Domain ?? "").Trim().ToLowerInvariant();
                if (webDomain.Length > 0)
                {
                    var webTitle = LinkTitles.Clean(e.Title, webDomain);
                    if (webTitle.Length > 0)
                    {
                        webTitleVisits[(webDomain, webTitle)] = webTitleVisits.GetValueOrDefault((webDomain, webTitle)) + 1;
                        if (!webTitleBestUrl.ContainsKey((webDomain, webTitle)) && IsSafeUrl(e.Url))
                            webTitleBestUrl[(webDomain, webTitle)] = (e.Url, 0);
                    }
                }
            }
        }

        var platforms = Platforms.Select(p => new PlatformTotal(p, platformSeconds.GetValueOrDefault(p))).ToList();
        var content = ContentKinds.Select(k => new ContentStat(
            k.Platform, k.ActivityType,
            timeline.Entries.Where(e => e.StartMs >= from && e.StartMs < to && Is(e, k)).Sum(e => Math.Max(0, e.ContentCount)),
            contentSeconds.GetValueOrDefault(k))).ToList();

        var days = period.Days.Select(day =>
        {
            long a = period.MidnightOf(day).ToUnixTimeMilliseconds(), b = period.MidnightOf(day.AddDays(1)).ToUnixTimeMilliseconds();
            var seconds = timeline.Segments.Sum(s => Overlap(s.StartMs, s.EndMs, a, b)) / 1000.0;
            return new DailyReportEntry(day, day.DayOfWeek, seconds);
        }).ToList();

        // The monthly graph: blocks of 7 days from the 1st, each the sum of the daily totals above (one calculation, no second pass over events).
        var weeks = period.Kind != ReportKind.Monthly ? new List<WeeklyReportEntry>() : Enumerable.Range(0, (period.DayCount + 6) / 7).Select(i =>
        {
            var block = days.Skip(i * 7).Take(7).ToList();
            return new WeeklyReportEntry(i + 1, block[0].Date, block[^1].Date, block.Sum(d => d.TotalSeconds));
        }).ToList();

        var activity = BuildActivityBreakdown(period, activityPeriods);

        return new ActivityReport(period.Kind, period.FirstDay, period.LastDay, period.Zone.Id, total, platforms,
            total - platforms.Sum(p => p.Seconds), content, days, period.StatusOn(today ?? LocalDate(DateTimeOffset.UtcNow, period.Zone)), weeks,
            BuildLinks(itemSeconds, itemVisits, itemBestUrl, webTitleSeconds, webTitleVisits, webTitleBestUrl), BuildSites(siteSeconds, noDomainSeconds),
            activity);
    }

    private static ActivityBreakdown? BuildActivityBreakdown(ReportPeriod period, IEnumerable<ActivityPeriod>? activityPeriods)
    {
        if (activityPeriods is null) return null;

        var categorySeconds = new Dictionary<string, double>(StringComparer.Ordinal);
        var categoryCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var items = new List<ActivityPeriodSummaryItem>();
        double totalSeconds = 0;
        double excludedSeconds = 0;
        int excludedCount = 0;

        foreach (var p in activityPeriods)
        {
            var clipStart = p.Start > period.Start ? p.Start : period.Start;
            var clipEnd = p.End < period.End ? p.End : period.End;
            if (clipEnd <= clipStart) continue;

            var sec = (clipEnd - clipStart).TotalSeconds;
            totalSeconds += sec;

            var isExcluded = p.Status == ActivityStatus.Excluded;
            var category = isExcluded ? ActivityCategoryExtensions.OtherUnknown : p.Category.ToContractString();
            var evidence = isExcluded ? EvidenceStateExtensions.Missing : p.EvidenceState.ToContractString();
            var status = p.Status.ToContractString();
            var method = p.Method.ToContractString();
            var appProcess = isExcluded ? null : p.Signals.AppProcess;
            var hasMedia = !isExcluded && p.Signals.HasMedia;

            if (isExcluded)
            {
                excludedCount++;
                excludedSeconds += sec;
            }

            categorySeconds[category] = categorySeconds.GetValueOrDefault(category) + sec;
            categoryCounts[category] = categoryCounts.GetValueOrDefault(category) + 1;

            items.Add(new ActivityPeriodSummaryItem(
                p.Id,
                clipStart,
                clipEnd,
                sec,
                category,
                evidence,
                status,
                method,
                appProcess,
                hasMedia));
        }

        if (items.Count == 0) return null;

        var categories = categorySeconds
            .Select(kv => new ActivityCategorySummary(kv.Key, kv.Value, categoryCounts[kv.Key]))
            .OrderByDescending(c => c.Seconds)
            .ThenBy(c => c.Category, StringComparer.Ordinal)
            .ToList();

        var orderedItems = items
            .OrderByDescending(i => i.Start)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .Take(MaxActivityPeriods)
            .ToList();

        return new ActivityBreakdown(totalSeconds, items.Count, excludedCount, excludedSeconds, categories, orderedItems);
    }

    // ---- the item lists and the site list --------------------------------------------------------------------------------------------

    private static bool IsContentKind(string platform, string activityType) =>
        ContentKinds.Any(k => k.Platform == platform && k.ActivityType == activityType);

    /// <summary>The cleaned title an item is grouped by; "" (untitled) for every title on a platform that has no item list or title.</summary>
    private static string ItemTitle(string platform, string? title, string? url, string activityType)
    {
        // YouTube behavior is strictly preserved as-is: tab title only, blank/generic goes to untitled
        if (platform == "youtube")
        {
            return LinkTitles.Clean(title, platform);
        }

        // Facebook: tab titles are withheld for privacy; neutral content title is derived only when a safe URL exists
        if (platform == "facebook")
        {
            if (IsSafeUrl(url))
            {
                var derived = DeriveSocialTitle(platform, activityType, url);
                if (derived.Length > 0) return derived;
            }
            return "";
        }

        // Instagram and TikTok: if a real title exists, use it; if missing/generic and a safe individual content URL exists, derive title
        var cleaned = LinkTitles.Clean(title, platform);
        if (cleaned.Length > 0) return cleaned;

        if ((platform == "instagram" || platform == "tiktok") && IsSafeUrl(url))
        {
            var derived = DeriveSocialTitle(platform, activityType, url);
            if (derived.Length > 0) return derived;
        }

        return "";
    }

    private static string DeriveSocialTitle(string platform, string activityType, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) return "";
            var last = segments[^1];
            if (segments.Length >= 2 && (segments[^2] is "reel" or "reels" or "video" or "videos" or "posts" or "photo" or "v"))
            {
                var kind = segments[^2] switch
                {
                    "reel" or "reels" => "Reel",
                    "video" or "videos" or "v" => "Video",
                    "posts" => "Post",
                    "photo" => "Photo",
                    _ => "Item"
                };
                return $"{kind} {last}";
            }
            if (last == "watch") return "Watch";
            if (last is "reel" or "reels") return "Reel";
            return char.ToUpperInvariant(activityType.FirstOrDefault()) + (activityType.Length > 1 ? activityType[1..] : "");
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// The four platforms in their fixed order, followed by website domains ordered by total seconds, each with its top items.
    /// Seconds come from the segments (union of events, cut at the period edges), visits from content_count, as for Content;
    /// both are grouped by (kind, title), so the lists add up to the Content numbers.
    /// </summary>
    private static List<PlatformLinks> BuildLinks(
        Dictionary<(string Platform, string ActivityType, string Title), double> seconds,
        Dictionary<(string Platform, string ActivityType, string Title), int> visits,
        Dictionary<(string Platform, string ActivityType, string Title), (string? Url, double Seconds)> bestUrls,
        Dictionary<(string Domain, string Title), double> webSeconds,
        Dictionary<(string Domain, string Title), int> webVisits,
        Dictionary<(string Domain, string Title), (string? Url, double Seconds)> webBestUrls)
    {
        var keys = seconds.Keys.Concat(visits.Keys).Distinct().ToList();
        var result = Platforms.Select(platform =>
        {
            var items = keys.Where(k => k.Platform == platform && k.Title.Length > 0)
                .Select(k => new LinkItem(k.Title, k.ActivityType, seconds.GetValueOrDefault(k), visits.GetValueOrDefault(k),
                    bestUrls.TryGetValue(k, out var bu) ? bu.Url : null))
                .OrderByDescending(i => i.Seconds).ThenByDescending(i => i.Visits)
                .ThenBy(i => i.Title, StringComparer.Ordinal).ThenBy(i => i.ActivityType, StringComparer.Ordinal)
                .ToList();
            var untitled = keys.Where(k => k.Platform == platform && k.Title.Length == 0).ToList();

            return new PlatformLinks(platform, items.Take(MaxItemsPerPlatform).ToList(),
                new UntitledLinks(untitled.Sum(k => seconds.GetValueOrDefault(k)), untitled.Sum(k => visits.GetValueOrDefault(k))),
                new LinkRemainder(Math.Max(0, items.Count - MaxItemsPerPlatform),
                    items.Skip(MaxItemsPerPlatform).Sum(i => i.Seconds), items.Skip(MaxItemsPerPlatform).Sum(i => i.Visits)));
        }).ToList();

        // Website links: one PlatformLinks entry per domain, ordered by total seconds descending
        var webKeys = webSeconds.Keys.Concat(webVisits.Keys).Distinct().ToList();
        var domains = webKeys.Select(k => k.Domain).Distinct()
            .OrderByDescending(d => webKeys.Where(k => k.Domain == d).Sum(k => webSeconds.GetValueOrDefault(k)))
            .ThenBy(d => d, StringComparer.Ordinal)
            .ToList();
        foreach (var domain in domains)
        {
            var items = webKeys.Where(k => k.Domain == domain)
                .Select(k => new LinkItem(k.Title, "webpage", webSeconds.GetValueOrDefault(k), webVisits.GetValueOrDefault(k),
                    webBestUrls.TryGetValue(k, out var wbu) ? wbu.Url : null))
                .OrderByDescending(i => i.Seconds).ThenByDescending(i => i.Visits)
                .ThenBy(i => i.Title, StringComparer.Ordinal)
                .ToList();
            result.Add(new PlatformLinks(domain, items.Take(MaxItemsPerPlatform).ToList(),
                new UntitledLinks(0, 0),
                new LinkRemainder(Math.Max(0, items.Count - MaxItemsPerPlatform),
                    items.Skip(MaxItemsPerPlatform).Sum(i => i.Seconds),
                    items.Skip(MaxItemsPerPlatform).Sum(i => i.Visits))));
        }
        return result;
    }

    private static SiteList BuildSites(Dictionary<string, double> seconds, double noDomainSeconds)
    {
        var all = seconds.Select(s => new SiteTime(s.Key, s.Value, s.Value < QuickVisitSeconds))
            .OrderByDescending(s => s.Seconds).ThenBy(s => s.Domain, StringComparer.Ordinal).ToList();
        var left = all.Skip(MaxSites).ToList();
        var quick = all.Where(s => s.QuickVisit).ToList();
        return new SiteList(all.Take(MaxSites).ToList(), new SiteRemainder(left.Count, left.Sum(s => s.Seconds) + noDomainSeconds),
            quick.Count, quick.Sum(s => s.Seconds));
    }

    /// <summary>
    /// True when the event is an actual piece of content, not a landing or navigation page that shares the activity type. A counted event
    /// (content_count above 0) always is. A continuation of the same content has count 0, so it is recognised by its stored address:
    /// the path holds an item after /reel, /reels, /shorts, /video, /live or /embed, or it is the YouTube /watch page (the id is in the
    /// query string, which is never stored), or a youtu.be link. The stored address is sanitized, so ids appear as *.
    /// </summary>
    internal static bool IsActualContent(TimelineEntry e)
    {
        if (e.ContentCount > 0) return true;
        if (!TryReadAddress(e.Raw, out var host, out var segments)) return false;
        if (host.EndsWith("youtu.be", StringComparison.OrdinalIgnoreCase)) return segments.Length >= 1;
        if (segments.Length >= 1 && segments[0] == "watch")
            return host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith("facebook.com", StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < segments.Length; i++)
            if (segments[i] is "reel" or "reels" or "shorts" or "video" or "videos" or "live" or "embed") return true;
        return false;
    }

    private static bool TryReadAddress(string rawEventJson, out string host, out string[] segments)
    {
        host = ""; segments = [];
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(rawEventJson);
            if (!doc.RootElement.TryGetProperty("url", out var u) || u.ValueKind != System.Text.Json.JsonValueKind.String) return false;
            if (!Uri.TryCreate(u.GetString(), UriKind.Absolute, out var uri)) return false;
            host = uri.Host;
            segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static bool Is(TimelineEntry e, (string Platform, string ActivityType) kind) =>
        string.Equals(e.Platform, kind.Platform, StringComparison.OrdinalIgnoreCase) && e.ActivityType == kind.ActivityType;

    private static long Overlap(long aStart, long aEnd, long bStart, long bEnd) => Math.Max(0, Math.Min(aEnd, bEnd) - Math.Max(aStart, bStart));

    /// <summary>
    /// True when the URL is safe to expose as a clickable link: HTTP(S) scheme only, no credentials, no masked segments (*).
    /// The URL is already sanitized by the extension (no query string, private IDs already masked).
    /// </summary>
    private static bool IsSafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
        if (url.Contains('*')) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        return true;
    }
}
