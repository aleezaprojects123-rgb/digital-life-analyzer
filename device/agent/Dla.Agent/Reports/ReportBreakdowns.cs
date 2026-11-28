using System.Text;

namespace Dla.Agent.Reports;

/// <summary>
/// One piece of content (a video, Short, Reel ...) as far as its tab title can tell: the same platform, kind and title is one item.
/// <see cref="Seconds"/> is the watching time inside the report period (a part of the platform's content time, never added on top).
/// <see cref="Visits"/> is the sum of content_count of the events that started in the period, so it agrees with the report's content counts.
/// <see cref="Url"/> is the sanitized page URL (null when masked, unavailable, or suppressed for privacy).
/// </summary>
public sealed record LinkItem(string Title, string ActivityType, double Seconds, int Visits, string? Url = null);

/// <summary>The items a list leaves out (beyond the top ones): how many, and their seconds and visits. Nothing is lost, so every list still adds up.</summary>
public sealed record LinkRemainder(int Items, double Seconds, int Visits);

/// <summary>Content time and visits whose tab title was missing, masked or generic, so they belong to no named item.</summary>
public sealed record UntitledLinks(double Seconds, int Visits);

/// <summary>
/// The top items of one platform. <see cref="Untitled"/> holds what has no usable title (the extension keeps no title on Facebook at all,
/// and this report never lists Facebook items). <see cref="NotListed"/> holds the items beyond the top <see cref="ReportGenerator.MaxItemsPerPlatform"/>.
/// Items + Untitled + NotListed = the platform's content seconds and counts.
/// </summary>
public sealed record PlatformLinks(string Platform, IReadOnlyList<LinkItem> Items, UntitledLinks Untitled, LinkRemainder NotListed);

/// <summary>
/// Time on one website (its domain). <see cref="QuickVisit"/> is true when the site's TOTAL time in the report's period is under
/// <see cref="ReportGenerator.QuickVisitSeconds"/> (a week's report judges the week, a month's the month, today's dashboard today).
/// </summary>
public sealed record SiteTime(string Domain, double Seconds, bool QuickVisit);

/// <summary>Sites beyond the cap of <see cref="ReportGenerator.MaxSites"/>, plus time on pages with no domain. <see cref="Sites"/> counts only named sites.</summary>
public sealed record SiteRemainder(int Sites, double Seconds);

/// <summary>
/// The sites outside the four supported platforms, biggest first. Listed + NotListed = the report's OtherPlatformsSeconds, so the platform
/// cards plus these sites add up to the total. <see cref="QuickVisitSites"/> and <see cref="QuickVisitSeconds"/> cover EVERY site, also the
/// ones the cap left out, so the headline of a "quick visits" list is never short.
/// </summary>
public sealed record SiteList(IReadOnlyList<SiteTime> Sites, SiteRemainder NotListed, int QuickVisitSites, double QuickVisitSeconds);

/// <summary>Cleans a stored tab title into the text items are grouped and shown by.</summary>
internal static class LinkTitles
{
    public const int MaxChars = 120;   // the extension already cuts at 120; the store may hold up to 2048, so it is cut again here

    /// <summary>
    /// The title as an item name, or "" when there is nothing useful: no title, blank, only the platform's own name (for example the tab of a
    /// YouTube page that has not loaded its video yet shows just "YouTube"). A leading notification counter "(3) " is removed, because it
    /// changes between visits to the same video. Whitespace is collapsed. Letter case is kept: "Cat" and "cat" are different titles.
    /// </summary>
    public static string Clean(string? raw, string platform)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var text = Collapse(raw);
        text = StripCounter(text);
        if (text.Length == 0) return "";

        var letters = new string(text.Where(char.IsLetterOrDigit).ToArray());
        if (string.Equals(letters, platform, StringComparison.OrdinalIgnoreCase)) return "";

        return Cut(text, MaxChars);
    }

    private static string Collapse(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var c in s)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>"(12) Title" -> "Title". Only a counter made of digits is removed.</summary>
    private static string StripCounter(string s)
    {
        if (s.Length < 3 || s[0] != '(') return s;
        var close = s.IndexOf(')');
        if (close < 2 || !s.AsSpan(1, close - 1).ToString().All(char.IsAsciiDigit)) return s;
        return s[(close + 1)..].TrimStart();
    }

    /// <summary>The first <paramref name="max"/> characters as Unicode scalar values, so an emoji is never cut in half.</summary>
    internal static string Cut(string s, int max)
    {
        if (s.EnumerateRunes().Count() <= max) return s;
        var sb = new StringBuilder();
        var n = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            if (n++ == max) break;
            sb.Append(rune.ToString());
        }
        return sb.ToString().TrimEnd();
    }
}
