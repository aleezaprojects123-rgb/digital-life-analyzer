using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dla.Agent.Link;
using Dla.Agent.Reports;
using Dla.Agent.Storage;
using static Dla.Agent.Tests.ReportTests;

namespace Dla.Agent.Tests;

/// <summary>Helper for the privacy guards: the report JSON without some of its top-level parts.</summary>
internal static class ReportPrivacy
{
    public static string Without(string json, params string[] properties)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        foreach (var p in properties) node.Remove(p);
        return node.ToJsonString();
    }
}

/// <summary>
/// The two breakdowns of a report: the top items of each platform by tab title (Links) and the other sites by domain (Sites).
/// All titles and domains here are made up. 2026-10-26 is a Monday; unless a test says otherwise the time zone is UTC.
/// </summary>
public class ReportBreakdownTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateOnly Monday = new(2026, 10, 26);
    private const string YtWatch = "https://www.youtube.com/watch";

    private static ActivityReport Week(params string[] events) => ReportGenerator.Build(ReportPeriod.Week(Monday, Utc), events, Monday);
    private static PlatformLinks L(ActivityReport r, string platform) => r.Links.Single(l => l.Platform == platform);
    private static DateTimeOffset At(int day, int h = 10, int m = 0, int s = 0) => T(2026, 10, day, h, m, s);

    /// <summary>The seconds and visits a platform's lists add up to (items + untitled + not listed).</summary>
    private static (double Seconds, int Visits) Sum(PlatformLinks l) =>
        (l.Items.Sum(i => i.Seconds) + l.Untitled.Seconds + l.NotListed.Seconds, l.Items.Sum(i => i.Visits) + l.Untitled.Visits + l.NotListed.Visits);

    // ===== Links ===========================================================================================================================

    [Fact]
    public void An_empty_period_still_lists_all_four_platforms_in_order_with_nothing_in_them()
    {
        var r = Week();
        Assert.Equal(["instagram", "youtube", "tiktok", "facebook"], r.Links.Select(l => l.Platform).ToArray());
        Assert.All(r.Links, l =>
        {
            Assert.Empty(l.Items);
            Assert.Equal(new UntitledLinks(0, 0), l.Untitled);
            Assert.Equal(new LinkRemainder(0, 0, 0), l.NotListed);
        });
        Assert.Empty(r.Sites.Sites);
        Assert.Equal((0, 0.0, 0, 0.0), (r.Sites.NotListed.Sites, r.Sites.NotListed.Seconds, r.Sites.QuickVisitSites, r.Sites.QuickVisitSeconds));
    }

    [Fact]
    public void The_same_title_is_one_item_time_adds_up_and_visits_are_the_sum_of_content_count()
    {
        var r = Week(
            Ev("a", At(27, 9), 100, "instagram", "reel", 1, title: "Funny Cat"),
            Ev("b", At(27, 10), 50, "instagram", "reel", 1, title: "Funny Cat"),
            Ev("b-more", At(27, 11), 30, "instagram", "reel", 0, title: "Funny Cat"));          // the same reel again: time, no visit

        var item = Assert.Single(L(r, "instagram").Items);
        Assert.Equal(new LinkItem("Funny Cat", "reel", 180, 2), item);
    }

    [Fact]
    public void A_different_kind_with_the_same_title_is_another_item_and_each_item_carries_its_kind()
    {
        var r = Week(
            Ev("v", At(27, 9), 100, "youtube", "video", 1, title: "Same Title"),
            Ev("s", At(27, 10), 40, "youtube", "short_video", 1, title: "Same Title"));

        Assert.Equal([new LinkItem("Same Title", "video", 100, 1, YtWatch), new LinkItem("Same Title", "short_video", 40, 1)], L(r, "youtube").Items.ToArray());
    }

    [Fact]
    public void A_leading_notification_counter_is_not_part_of_the_title()
    {
        var r = Week(
            Ev("a", At(27, 9), 10, "youtube", "video", 1, title: "(3) Funny Cat"),
            Ev("b", At(27, 10), 10, "youtube", "video", 1, title: "Funny Cat"),
            Ev("c", At(27, 11), 10, "youtube", "video", 1, title: "(12)   Funny Cat"),
            Ev("d", At(27, 12), 10, "youtube", "video", 1, title: "(7)Funny Cat"));

        Assert.Equal([new LinkItem("Funny Cat", "video", 40, 4, YtWatch)], L(r, "youtube").Items.ToArray());
    }

    [Fact]
    public void Only_a_counter_made_of_digits_is_removed_and_a_title_that_is_only_a_counter_is_untitled()
    {
        var r = Week(
            Ev("a", At(27, 9), 10, "youtube", "video", 1, title: "(abc) Funny Cat"),
            Ev("b", At(27, 10), 10, "youtube", "video", 1, title: "(3)"),
            Ev("c", At(27, 11), 10, "youtube", "video", 1, title: "Funny (3) Cat"),
            Ev("d", At(27, 12), 10, "youtube", "video", 1, title: "() Funny Cat"));          // empty brackets are not a counter

        var youtube = L(r, "youtube");
        Assert.Equal(["() Funny Cat", "(abc) Funny Cat", "Funny (3) Cat"], youtube.Items.Select(i => i.Title).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new UntitledLinks(10, 1), youtube.Untitled);
    }

    [Fact]
    public void White_space_is_collapsed_but_letter_case_is_kept()
    {
        var r = Week(
            Ev("a", At(27, 9), 10, "youtube", "video", 1, title: "Funny   Cat\t"),
            Ev("b", At(27, 10), 10, "youtube", "video", 1, title: "  Funny Cat"),
            Ev("c", At(27, 11), 10, "youtube", "video", 1, title: "funny cat"));

        Assert.Equal([new LinkItem("Funny Cat", "video", 20, 2, YtWatch), new LinkItem("funny cat", "video", 10, 1, YtWatch)], L(r, "youtube").Items.ToArray());
    }

    [Theory]
    [InlineData("youtube", "video", null)]
    [InlineData("youtube", "video", "")]
    [InlineData("youtube", "video", "   ")]
    [InlineData("youtube", "video", "YouTube")]
    [InlineData("youtube", "video", "youtube")]
    [InlineData("youtube", "video", "  YOUTUBE ")]
    [InlineData("youtube", "short_video", "(2) YouTube")]
    [InlineData("instagram", "reel", "Instagram")]
    [InlineData("tiktok", "short_video", "TikTok")]
    public void A_missing_blank_or_generic_title_goes_to_untitled_not_to_an_item(string platform, string kind, string? title)
    {
        var r = Week(Ev("a", At(27, 9), 60, platform, kind, 1, title: title));

        var links = L(r, platform);
        Assert.Empty(links.Items);
        Assert.Equal(new UntitledLinks(60, 1), links.Untitled);
    }

    [Fact]
    public void Another_platforms_name_is_a_real_title()
    {
        var r = Week(Ev("a", At(27, 9), 60, "youtube", "video", 1, title: "Instagram"));
        Assert.Equal([new LinkItem("Instagram", "video", 60, 1, YtWatch)], L(r, "youtube").Items.ToArray());
    }

    [Fact]
    public void Facebook_never_lists_items_even_if_a_title_was_stored_it_only_has_untitled_time_and_visits()
    {
        var r = Week(
            Ev("a", At(27, 9), 100, "facebook", "reel", 1, title: "Some Post"),
            Ev("b", At(27, 10), 20, "facebook", "reel", 0, title: "Some Post"));

        var facebook = L(r, "facebook");
        Assert.Empty(facebook.Items);
        Assert.Equal(new UntitledLinks(120, 1), facebook.Untitled);
        Assert.Equal(new LinkRemainder(0, 0, 0), facebook.NotListed);
    }

    [Fact]
    public void A_title_is_cut_at_120_characters_and_an_emoji_is_never_cut_in_half()
    {
        var exact = new string('x', 120);
        var tooLong = new string('y', 130);
        var emoji = new string('a', 119) + "\U0001F600\U0001F600";     // 121 characters; the 120th is the first emoji (two UTF-16 units)
        var r = Week(
            Ev("a", At(27, 9), 10, "youtube", "video", 1, title: exact),
            Ev("b", At(27, 10), 20, "youtube", "video", 1, title: tooLong),
            Ev("c", At(27, 11), 30, "youtube", "video", 1, title: emoji));

        var titles = L(r, "youtube").Items.Select(i => i.Title).ToArray();
        Assert.Contains(exact, titles);
        Assert.Contains(new string('y', 120), titles);
        var cutEmoji = Assert.Single(titles, t => t.StartsWith('a'));
        Assert.Equal(120, cutEmoji.EnumerateRunes().Count());
        Assert.EndsWith("\U0001F600", cutEmoji);
        Assert.NotNull(new UTF8Encoding(false, true).GetBytes(cutEmoji));      // would throw on a lone surrogate
        Assert.All(titles, t => Assert.True(t.EnumerateRunes().Count() <= 120));
    }

    [Fact]
    public void Only_the_top_items_up_to_the_cap_of_a_platform_are_listed_and_the_rest_are_summed_in_not_listed()
    {
        // 55 titles with 590, 580, ... 50 seconds (T01 is the biggest), one visit each
        // Events spaced 11 minutes apart so none overlap (max duration 590s < 660s spacing)
        var events = Enumerable.Range(1, 55).Select(i => Ev($"e{i}", At(27, 8) + TimeSpan.FromMinutes(i * 11), 600 - i * 10, "tiktok", "short_video", 1, title: $"T{i:00}")).ToArray();
        var r = Week(events);

        var links = L(r, "tiktok");
        Assert.Equal(ReportGenerator.MaxItemsPerPlatform, links.Items.Count);
        Assert.Equal(Enumerable.Range(1, ReportGenerator.MaxItemsPerPlatform).Select(i => $"T{i:00}").ToArray(), links.Items.Select(i => i.Title).ToArray());
        Assert.Equal(new LinkRemainder(5, 90 + 80 + 70 + 60 + 50, 5), links.NotListed);  // T51=90s, T52=80s, T53=70s, T54=60s, T55=50s
        Assert.Equal((r.ContentStat("tiktok", "short_video").WatchSeconds, 55), Sum(links));
    }

    [Fact]
    public void Items_are_ordered_by_seconds_then_visits_then_title()
    {
        var r = Week(
            Ev("a", At(27, 9), 60, "instagram", "reel", 1, title: "A"),
            Ev("c1", At(27, 10), 30, "instagram", "reel", 1, title: "C"), Ev("c2", At(27, 11), 30, "instagram", "reel", 1, title: "C"),     // C happens BEFORE B on purpose
            Ev("b1", At(27, 12), 30, "instagram", "reel", 1, title: "B"), Ev("b2", At(27, 13), 30, "instagram", "reel", 1, title: "B"),
            Ev("z", At(27, 14), 90, "instagram", "reel", 1, title: "Z"));

        // Z 90 s; then B, C and A all 60 s: B and C have 2 visits (B before C by title, not by when they happened), A has 1
        Assert.Equal(["Z", "B", "C", "A"], L(r, "instagram").Items.Select(i => i.Title).ToArray());
    }

    [Fact]
    public void A_content_count_above_one_is_summed_as_it_is_for_the_content_counts()
    {
        // the contract says 0 or 1, but the store accepts any whole number and the report's own rule is "the sum of content_count"
        var r = Week(Ev("a", At(27, 9), 60, "youtube", "video", 3, title: "Triple"), Ev("b", At(27, 10), 60, "youtube", "video", 2, title: "Triple"));

        Assert.Equal([new LinkItem("Triple", "video", 120, 5, YtWatch)], L(r, "youtube").Items.ToArray());
        Assert.Equal(5, r.ContentStat("youtube", "video").Count);
    }

    [Fact]
    public void Time_on_a_platform_page_of_another_kind_is_never_an_item_or_untitled_even_if_its_address_looks_like_one()
    {
        // a youtube "webpage" at /watch is content by address (IsActualContent) but not one of the reported content kinds
        var r = Week(
            Ev("w", At(27, 9), 500, "youtube", "webpage", 0, url: "https://www.youtube.com/watch", title: "Looks like a video"),
            Ev("p", At(27, 10), 300, "instagram", "post", 1, url: "https://www.instagram.com/p/*", title: "A post"),
            Ev("v", At(27, 11), 60, "youtube", "video", 1, title: "Real Video"));

        var youtube = L(r, "youtube");
        Assert.Equal([new LinkItem("Real Video", "video", 60, 1, YtWatch)], youtube.Items.ToArray());
        Assert.Equal(new UntitledLinks(0, 0), youtube.Untitled);
        Assert.Equal(new UntitledLinks(0, 0), L(r, "instagram").Untitled);
        Assert.Empty(L(r, "instagram").Items);
        Assert.Equal(560, r.PlatformTotal("youtube").Seconds);       // the page time is still platform time
    }

    [Fact]
    public void Items_untitled_and_not_listed_add_up_to_the_content_seconds_and_counts_of_every_platform()
    {
        var r = Week(
            Ev("i1", At(27, 9), 100, "instagram", "reel", 1, title: "R1"), Ev("i2", At(27, 10), 50, "instagram", "reel", 1), Ev("i3", At(27, 11), 25, "instagram", "reel", 0, title: "R1"),
            Ev("y1", At(27, 12), 200, "youtube", "video", 1, title: "V1"), Ev("y2", At(27, 13), 40, "youtube", "short_video", 1, title: "S1"), Ev("y3", At(27, 14), 15, "youtube", "short_video", 1),
            Ev("y4", At(27, 15), 600, "youtube", "webpage", url: "https://www.youtube.com"),
            Ev("t1", At(27, 16), 80, "tiktok", "short_video", 1, title: "K1"),
            Ev("f1", At(27, 17), 70, "facebook", "reel", 1, title: "ignored"), Ev("f2", At(27, 18), 5, "facebook", "reel", url: "https://www.facebook.com/reel", title: "Landing"),
            Ev("o1", At(27, 19), 33, title: "Not a platform"));

        foreach (var platform in ReportGenerator.Platforms)
        {
            var kinds = ReportGenerator.ContentKinds.Where(k => k.Platform == platform).ToArray();
            var expectedSeconds = kinds.Sum(k => r.ContentStat(k.Platform, k.ActivityType).WatchSeconds);
            var expectedVisits = kinds.Sum(k => r.ContentStat(k.Platform, k.ActivityType).Count);
            Assert.Equal((expectedSeconds, expectedVisits), Sum(L(r, platform)));
        }
        Assert.Equal(r.TotalSeconds, r.Platforms.Sum(p => p.Seconds) + r.OtherPlatformsSeconds);
    }

    [Fact]
    public void A_landing_page_with_a_title_is_platform_time_but_never_an_item()
    {
        var r = Week(
            Ev("landing", At(27, 9), 100, "instagram", "reel", 0, url: "https://www.instagram.com/reels", title: "Landing"),
            Ev("real", At(27, 10), 50, "instagram", "reel", 1, title: "Real"));

        Assert.Equal([new LinkItem("Real", "reel", 50, 1)], L(r, "instagram").Items.ToArray());
        Assert.Equal(new UntitledLinks(0, 0), L(r, "instagram").Untitled);
        Assert.Equal(150, r.PlatformTotal("instagram").Seconds);
    }

    [Fact]
    public void Overlapping_events_count_a_moment_once_and_it_goes_to_the_event_that_started_later()
    {
        // A 10:00-10:10 and B 10:05-10:15: A keeps 10:00-10:05, B has 10:05-10:15 (900 s in all, not 1200)
        var r = Week(
            Ev("a", At(27, 10, 0), 600, "instagram", "reel", 1, title: "A"),
            Ev("b", At(27, 10, 5), 600, "instagram", "reel", 1, title: "B"));

        Assert.Equal([new LinkItem("B", "reel", 600, 1), new LinkItem("A", "reel", 300, 1)], L(r, "instagram").Items.ToArray());
        Assert.Equal(900, Sum(L(r, "instagram")).Seconds);
    }

    [Fact]
    public void An_event_across_the_start_of_the_week_counts_its_time_in_the_week_but_its_visit_where_it_started()
    {
        var before = Ev("before", At(25, 23, 55), 600, "instagram", "reel", 1, title: "Edge");                       // Sunday 25 Oct 23:55: 5 min of it are in Monday
        var week = Week(before, Ev("late", T(2026, 11, 1, 23, 55), 600, "instagram", "reel", 1, title: "Late"));     // Sunday 1 Nov 23:55: 5 min in the week
        var items = L(week, "instagram").Items.ToDictionary(i => i.Title);
        Assert.Equal(new LinkItem("Edge", "reel", 300, 0), items["Edge"]);      // time yes, visit no (it started the week before)
        Assert.Equal(new LinkItem("Late", "reel", 300, 1), items["Late"]);      // the visit is here, the other 5 minutes are next week
        Assert.Equal((week.ContentStat("instagram", "reel").WatchSeconds, 1), Sum(L(week, "instagram")));
    }

    [Fact]
    public void A_months_edges_work_the_same_way()
    {
        var line = Ev("m", T(2026, 10, 31, 23, 55), 600, "youtube", "video", 1, title: "Month End");
        var october = ReportGenerator.Build(ReportPeriod.Month(2026, 10, Utc), [line], new DateOnly(2026, 11, 1));
        var november = ReportGenerator.Build(ReportPeriod.Month(2026, 11, Utc), [line], new DateOnly(2026, 11, 1));

        Assert.Equal([new LinkItem("Month End", "video", 300, 1, YtWatch)], L(october, "youtube").Items.ToArray());
        Assert.Equal([new LinkItem("Month End", "video", 300, 0, YtWatch)], L(november, "youtube").Items.ToArray());
    }

    [Fact]
    public void Days_follow_the_reports_time_zone_not_UTC()
    {
        var plusFive = TimeZoneInfo.CreateCustomTimeZone("Test+5", TimeSpan.FromHours(5), "Test+5", "Test+5");
        // Sunday 20:00 UTC is Monday 01:00 at UTC+5
        var line = Ev("z", T(2026, 10, 25, 20), 600, "instagram", "reel", 1, title: "Zone", domain: "zone.example.org");

        var local = ReportGenerator.Build(ReportPeriod.Week(Monday, plusFive), [line], Monday);
        var utc = ReportGenerator.Build(ReportPeriod.Week(Monday, Utc), [line], Monday);

        Assert.Equal([new LinkItem("Zone", "reel", 600, 1)], L(local, "instagram").Items.ToArray());
        Assert.Empty(L(utc, "instagram").Items);
    }

    [Fact]
    public void A_zero_length_event_keeps_its_visit_and_adds_no_time()
    {
        var r = Week(Ev("z", At(27, 9), 0, "youtube", "video", 1, title: "Blink"));
        Assert.Equal([new LinkItem("Blink", "video", 0, 1, YtWatch)], L(r, "youtube").Items.ToArray());
    }

    [Fact]
    public void Two_different_videos_with_the_same_title_cannot_be_told_apart_and_are_one_item()
    {
        // The stored address masks the video id, so the title is the only identity. This test records that limit.
        var r = Week(
            Ev("v1", At(27, 9), 100, "youtube", "video", 1, url: "https://www.youtube.com/watch", title: "Episode"),
            Ev("v2", At(27, 10), 100, "youtube", "video", 1, url: "https://www.youtube.com/watch", title: "Episode"));

        Assert.Equal([new LinkItem("Episode", "video", 200, 2, YtWatch)], L(r, "youtube").Items.ToArray());
    }

    [Fact]
    public void Other_platforms_never_get_items_and_the_platform_name_in_any_letter_case_still_counts()
    {
        var r = Week(
            Ev("r", At(27, 9), 60, "reddit", "post", 1, title: "A post", domain: ""),
            Ev("u", At(27, 10), 60, title: "Some page", domain: ""),
            Ev("up", At(27, 11), 60, "Instagram", "reel", 1, title: "Upper Platform", domain: ""));

        Assert.Equal(["Upper Platform"], L(r, "instagram").Items.Select(i => i.Title).ToArray());
        Assert.Equal(0, r.Links.Where(l => l.Platform != "instagram").Sum(l => l.Items.Count + l.Untitled.Visits + l.NotListed.Items));
    }

    [Fact]
    public void Website_navigation_events_count_as_visits_for_each_page_title()
    {
        var r = Week(
            Ev("w1", At(27, 9), 100, domain: "w3schools.com", title: "PHP Tutorial"),
            Ev("w2", At(27, 10), 200, domain: "w3schools.com", title: "PHP Tutorial"),
            Ev("w3", At(27, 11), 50, domain: "w3schools.com", title: "HTML Tutorial"));

        var w3 = r.Links.Single(l => l.Platform == "w3schools.com");
        Assert.Equal(2, w3.Items.Count);
        var php = w3.Items.Single(i => i.Title == "PHP Tutorial");
        Assert.Equal(300, php.Seconds);
        Assert.Equal(2, php.Visits); // 2 recorded navigation events = 2 visits
        var html = w3.Items.Single(i => i.Title == "HTML Tutorial");
        Assert.Equal(50, html.Seconds);
        Assert.Equal(1, html.Visits); // 1 recorded navigation event = 1 visit
    }

    [Fact]
    public void Quotes_markup_and_unicode_in_a_title_survive_the_json_unchanged()
    {
        const string title = "He said \"hi\" <b>&amp; \\ / ☃ \U0001F600 اردو";
        var r = Week(Ev("a", At(27, 9), 60, "youtube", "video", 1, title: title));

        var json = JsonDocument.Parse(ReportJson.Serialize(r)).RootElement;
        Assert.Equal(title, json.GetProperty("links")[1].GetProperty("items")[0].GetProperty("title").GetString());
    }

    // ===== Sites ===========================================================================================================================

    [Fact]
    public void Sites_plus_not_listed_equal_the_other_platforms_seconds_exactly_and_with_the_platform_cards_the_total()
    {
        var r = Week(
            Ev("ig", At(27, 9), 100, "instagram", "reel", 1, title: "R"),
            Ev("yt", At(27, 10), 200, "youtube", "video", 1, title: "V", domain: "youtube.com"),
            Ev("a", At(27, 11), 400, domain: "news.example.org"),
            Ev("b", At(27, 12), 250, domain: "docs.example.org"),
            Ev("c", At(28, 9), 125, domain: "news.example.org"),
            Ev("d", At(28, 10), 33, "google", "messaging", domain: "mail.example.net"),
            Ev("e", At(28, 11), 7, domain: ""));                                                  // a page with no domain

        Assert.Equal(r.OtherPlatformsSeconds, r.Sites.Sites.Sum(s => s.Seconds) + r.Sites.NotListed.Seconds);
        Assert.Equal(r.TotalSeconds, r.Platforms.Sum(p => p.Seconds) + r.Sites.Sites.Sum(s => s.Seconds) + r.Sites.NotListed.Seconds);
        Assert.Equal(815, r.OtherPlatformsSeconds);
        Assert.Equal(7, r.Sites.NotListed.Seconds);             // the page with no domain
        Assert.Equal(0, r.Sites.NotListed.Sites);               // ... is time without a site, not a site
    }

    [Fact]
    public void The_four_platforms_are_not_sites_but_webmail_and_chat_domains_are()
    {
        var r = Week(
            Ev("yt", At(27, 9), 100, "youtube", "webpage", domain: "youtube.com"),
            Ev("ig", At(27, 10), 100, "instagram", "social_feed", domain: "instagram.com"),
            Ev("tt", At(27, 11), 100, "tiktok", "social_feed", domain: "tiktok.com"),
            Ev("fb", At(27, 12), 100, "facebook", "social_feed", domain: "facebook.com"),
            Ev("mail", At(27, 13), 60, "google", "messaging", domain: "google.com"),
            Ev("chat", At(27, 14), 45, "unknown", "messaging", domain: "slack.com"));

        Assert.Equal(["google.com", "slack.com"], r.Sites.Sites.Select(s => s.Domain).ToArray());
    }

    [Theory]
    [InlineData(149, 150, true)]      // 299 s in all
    [InlineData(150, 150, false)]     // exactly 300 s is not under 300
    [InlineData(151, 150, false)]
    [InlineData(299, 0, true)]
    [InlineData(300, 0, false)]
    [InlineData(301, 0, false)]
    public void A_site_is_a_quick_visit_when_its_total_in_the_period_is_under_300_seconds(int first, int second, bool quick)
    {
        var events = second == 0
            ? new[] { Ev("a", At(27, 9), first, domain: "edge.example.org") }
            : new[] { Ev("a", At(27, 9), first, domain: "edge.example.org"), Ev("b", At(28, 9), second, domain: "edge.example.org") };

        var site = Assert.Single(Week(events).Sites.Sites);
        Assert.Equal(quick, site.QuickVisit);
        Assert.Equal(300, ReportGenerator.QuickVisitSeconds);
    }

    [Fact]
    public void The_total_of_all_visits_decides_not_each_visit()
    {
        var r = Week(
            Ev("a", At(27, 9), 200, domain: "twice.example.org"), Ev("b", At(28, 9), 200, domain: "twice.example.org"),     // 400 s in all: not quick
            Ev("c", At(27, 10), 200, domain: "once.example.org"));                                                           // 200 s: quick

        Assert.Equal([("twice.example.org", 400.0, false), ("once.example.org", 200.0, true)], r.Sites.Sites.Select(s => (s.Domain, s.Seconds, s.QuickVisit)).ToArray());
        Assert.Equal((1, 200.0), (r.Sites.QuickVisitSites, r.Sites.QuickVisitSeconds));
    }

    [Fact]
    public void The_same_site_in_any_letter_case_and_on_any_day_is_one_site()
    {
        var r = Week(
            Ev("a", At(27, 9), 100, domain: "Mixed.Example.org"), Ev("b", At(29, 9), 50, domain: "mixed.example.org"), Ev("c", At(30, 9), 25, domain: " MIXED.example.ORG "));

        Assert.Equal([new SiteTime("mixed.example.org", 175, true)], r.Sites.Sites.ToArray());
    }

    [Fact]
    public void Sites_are_ordered_by_seconds_then_domain_and_overlapping_time_counts_once()
    {
        var r = Week(
            Ev("a", At(27, 9), 100, domain: "b.example.org"),
            Ev("b", At(27, 10), 100, domain: "a.example.org"),
            Ev("c", At(27, 11), 500, domain: "big.example.org"),
            Ev("d", At(27, 11, 5), 100, domain: "inner.example.org"));           // inside c's last part: it takes those 100 s from c

        Assert.Equal([("big.example.org", 400.0), ("a.example.org", 100.0), ("b.example.org", 100.0), ("inner.example.org", 100.0)],
            r.Sites.Sites.Select(s => (s.Domain, s.Seconds)).ToArray());
        Assert.Equal(700, r.Sites.Sites.Sum(s => s.Seconds));
    }

    [Fact]
    public void Site_time_is_cut_at_the_period_edges_and_follows_the_time_zone()
    {
        var plusFive = TimeZoneInfo.CreateCustomTimeZone("Test+5", TimeSpan.FromHours(5), "Test+5", "Test+5");
        var line = Ev("e", T(2026, 10, 25, 23, 55), 600, domain: "edge.example.org");      // Sunday 23:55 UTC -> Monday 04:55 at UTC+5

        var utc = ReportGenerator.Build(ReportPeriod.Week(Monday, Utc), [line], Monday);
        var local = ReportGenerator.Build(ReportPeriod.Week(Monday, plusFive), [line], Monday);

        Assert.Equal(300, Assert.Single(utc.Sites.Sites).Seconds);
        Assert.Equal(600, Assert.Single(local.Sites.Sites).Seconds);
    }

    [Fact]
    public void The_site_list_is_capped_at_100_and_the_rest_is_summed_but_the_quick_totals_cover_every_site()
    {
        // 105 sites: s001 has 1050 s, s002 has 1040 s ... every one 10 s less; the last five have 50, 40, 30, 20, 10 s
        var events = Enumerable.Range(1, 105).Select(i => Ev($"e{i}", At(27, 0) + TimeSpan.FromMinutes((i - 1) * 20), 1060 - i * 10, domain: $"s{i:000}.example.org")).ToArray();
        var r = Week(events);

        Assert.Equal(ReportGenerator.MaxSites, r.Sites.Sites.Count);
        Assert.Equal("s001.example.org", r.Sites.Sites[0].Domain);
        Assert.Equal("s100.example.org", r.Sites.Sites[^1].Domain);
        Assert.Equal(new SiteRemainder(5, 50 + 40 + 30 + 20 + 10), r.Sites.NotListed);
        Assert.Equal(r.OtherPlatformsSeconds, r.Sites.Sites.Sum(s => s.Seconds) + r.Sites.NotListed.Seconds);
        // quick = under 300 s: s076 (300 s) is not, s077 ... s105 are (29 sites)
        Assert.Equal(29, r.Sites.QuickVisitSites);
        Assert.Equal(Enumerable.Range(77, 29).Sum(i => 1060 - i * 10), r.Sites.QuickVisitSeconds);
        Assert.Equal(24, r.Sites.Sites.Count(s => s.QuickVisit));       // s077 ... s100 are listed; the other 5 are in NotListed
    }

    [Fact]
    public void Sites_take_no_part_in_the_platform_cards_and_the_platform_totals_stay_as_they_were()
    {
        var events = new[]
        {
            Ev("ig", At(27, 9), 100, "instagram", "reel", 1, title: "R"), Ev("yt", At(27, 10), 200, "youtube", "video", 1, title: "V"),
            Ev("o", At(27, 11), 300, domain: "other.example.org"),
        };
        var r = Week(events);

        Assert.Equal([100.0, 200, 0, 0], r.Platforms.Select(p => p.Seconds).ToArray());
        Assert.Equal(300, r.OtherPlatformsSeconds);
        Assert.Equal(600, r.TotalSeconds);
    }

    // ===== the dashboard, the store and the route ====================================================================================

    [Fact]
    public void Todays_dashboard_carries_the_same_links_and_sites_as_the_days_report()
    {
        var day = new DateOnly(2026, 10, 27);
        var report = ReportGenerator.Build(ReportPeriod.Day(day, Utc),
            [Ev("a", At(27, 9), 100, "youtube", "video", 1, title: "Today Video"), Ev("b", At(27, 10), 250, domain: "today.example.org")], day);

        var dash = DashboardToday.From(report);

        Assert.Same(report.Links, dash.Links);
        Assert.Same(report.Sites, dash.Sites);
        Assert.Equal("Today Video", dash.Links.Single(l => l.Platform == "youtube").Items.Single().Title);
        Assert.Equal(new SiteTime("today.example.org", 250, true), dash.Sites.Sites.Single());
    }

    [Fact]
    public void The_json_has_exactly_these_names_for_the_new_parts_and_they_come_after_the_old_ones()
    {
        var r = Week(Ev("a", At(27, 9), 100, "youtube", "video", 1, title: "Name Check"), Ev("b", At(27, 10), 50, domain: "names.example.org"));
        var root = JsonDocument.Parse(ReportJson.Serialize(r)).RootElement;
        string[] Names(JsonElement e) => e.EnumerateObject().Select(p => p.Name).ToArray();

        Assert.Equal(["kind", "firstDay", "lastDay", "timeZoneId", "totalSeconds", "platforms", "otherPlatformsSeconds", "content", "days", "status", "weeks", "links", "sites"], Names(root));
        var youtube = root.GetProperty("links")[1];
        Assert.Equal(["platform", "items", "untitled", "notListed"], Names(youtube));
        Assert.Equal(["title", "activityType", "seconds", "visits", "url"], Names(youtube.GetProperty("items")[0]));
        Assert.Equal(["seconds", "visits"], Names(youtube.GetProperty("untitled")));
        Assert.Equal(["items", "seconds", "visits"], Names(youtube.GetProperty("notListed")));
        var sites = root.GetProperty("sites");
        Assert.Equal(["sites", "notListed", "quickVisitSites", "quickVisitSeconds"], Names(sites));
        Assert.Equal(["domain", "seconds", "quickVisit"], Names(sites.GetProperty("sites")[0]));
        Assert.Equal(["sites", "seconds"], Names(sites.GetProperty("notListed")));
    }

    [Fact]
    public void A_report_from_the_real_store_has_the_same_links_and_sites_and_a_stored_title_is_cut_to_120_characters()
    {
        using var dir = new TempData();
        Directory.CreateDirectory(dir.DataDir);
        var lines = new[]
        {
            Ev("a", At(27, 9), 100, "youtube", "video", 1, title: "Stored Video"),
            Ev("b", At(27, 10), 100, "youtube", "video", 1, title: new string('q', 3000)),      // the store keeps 2048 characters
            Ev("c", At(27, 11), 250, domain: "stored.example.org"),
        };
        using var store = SqliteEventStore.Open(Path.Combine(dir.DataDir, "dla.db"), () => T(2026, 11, 1, 12));
        store.Append(lines);

        var today = new DateOnly(2026, 11, 1);
        var fromStore = new ReportGenerator(store, Utc, () => T(2026, 11, 1, 12)).GetWeeklyReport(Monday);
        var pure = ReportGenerator.Build(ReportPeriod.Week(Monday, Utc), store.Read(), today);

        Assert.Equal(ReportJson.Serialize(pure), ReportJson.Serialize(fromStore));
        var items = L(fromStore, "youtube").Items;
        Assert.Contains(new LinkItem("Stored Video", "video", 100, 1, YtWatch), items);
        Assert.Contains(items, i => i.Title == new string('q', 120));
        Assert.Equal([new SiteTime("stored.example.org", 250, true)], fromStore.Sites.Sites.ToArray());
    }

    [Fact]
    public void The_UI_routes_serve_the_new_fields_on_the_weekly_monthly_and_today_answers()
    {
        using var dir = new TempData();
        Directory.CreateDirectory(dir.DataDir);
        using var store = SqliteEventStore.Open(Path.Combine(dir.DataDir, "dla.db"), () => T(2026, 10, 29, 12));
        store.Append([Ev("a", At(27, 9), 100, "youtube", "video", 1, title: "Route Video"), Ev("b", At(27, 10), 50, domain: "route.example.org")]);
        var service = new ReportService(new ReportGenerator(store, Utc, () => T(2026, 10, 29, 12)));
        var ui = new UiAccess("R0uteR0uteR0uteR0uteR0uteR0uteR0uteR0uteR0u", Path.Combine(Path.GetTempPath(), "never-written.token"));
        var config = LinkTestData.Config(49721, LinkTestData.ChromeId);
        var status = new FixedStatus(new AgentStatus(true, true, 2));

        string Get(string path)
        {
            var raw = LinkTestData.Request(49721, "GET", path, origin: null, extra: $"{UiAccess.TokenHeader}: {ui.Token}\r\n");
            var answer = LocalStatusLink.Evaluate(raw[..raw.IndexOf("\r\n\r\n", StringComparison.Ordinal)], config, status, reports: service, ui: ui);
            Assert.Equal(200, answer.Status);
            return answer.Json!;
        }

        foreach (var path in new[] { "/reports/weekly/current", "/reports/monthly/current", "/dashboard/today" })
        {
            var root = JsonDocument.Parse(Get(path)).RootElement;
            Assert.Equal(4, root.GetProperty("links").GetArrayLength());
            Assert.True(root.GetProperty("sites").TryGetProperty("quickVisitSites", out _));
        }
        Assert.Contains("Route Video", Get("/reports/weekly/current"));
        Assert.Contains("route.example.org", Get("/reports/weekly/current"));
    }

    [Fact]
    public void A_safe_unmasked_url_appears_on_the_link_item()
    {
        var r = Week(Ev("a", At(27, 9), 100, domain: "docs.example.org", 
            title: "API Reference", url: "https://docs.example.org/api/v2/reference"));
        var item = Assert.Single(r.Links.Single(l => l.Platform == "docs.example.org").Items);
        Assert.Equal("API Reference", item.Title);
        Assert.Equal("https://docs.example.org/api/v2/reference", item.Url);
    }

    [Fact]
    public void A_masked_url_containing_star_produces_no_clickable_url_on_the_item()
    {
        var r = Week(Ev("a", At(27, 9), 100, "instagram", "reel", 1, 
            url: "https://www.instagram.com/reels/*", title: "Funny Reel"));
        // chatgpt conversation with masked url
        var r2 = Week(Ev("b", At(27, 10), 100, domain: "chatgpt.com", 
            title: "React hooks", url: "https://chatgpt.com/c/*"));
        var item2 = Assert.Single(r2.Links.Single(l => l.Platform == "chatgpt.com").Items);
        Assert.Equal("React hooks", item2.Title);
        Assert.Null(item2.Url);
    }

    [Fact]
    public void A_null_or_empty_url_produces_no_url_on_the_item()
    {
        var r = Week(Ev("a", At(27, 9), 100, domain: "w3schools.com", 
            title: "JS Arrays", url: ""));
        var item = Assert.Single(r.Links.Single(l => l.Platform == "w3schools.com").Items);
        Assert.Null(item.Url);
    }

    [Fact]
    public void Unsafe_schemes_or_credentials_produce_no_url_on_the_item()
    {
        var r1 = Week(Ev("a", At(27, 9), 100, domain: "bad.example.org", 
            title: "XSS", url: "javascript:alert(1)"));
        var item1 = Assert.Single(r1.Links.Single(l => l.Platform == "bad.example.org").Items);
        Assert.Null(item1.Url);

        var r2 = Week(Ev("b", At(27, 10), 100, domain: "bad.example.org", 
            title: "Creds", url: "https://user:pass@bad.example.org/page"));
        var item2 = Assert.Single(r2.Links.Single(l => l.Platform == "bad.example.org").Items);
        Assert.Null(item2.Url);
    }

    [Fact]
    public void When_multiple_events_share_a_title_the_url_from_the_longest_event_wins()
    {
        var r = Week(
            Ev("a", At(27, 9), 300, domain: "docs.example.org", 
               title: "Getting Started", url: "https://docs.example.org/getting-started"),
            Ev("b", At(27, 10), 100, domain: "docs.example.org", 
               title: "Getting Started", url: "https://docs.example.org/getting-started/intro"));
        var item = Assert.Single(r.Links.Single(l => l.Platform == "docs.example.org").Items);
        Assert.Equal("https://docs.example.org/getting-started", item.Url);
    }

    [Fact]
    public void Website_links_url_field_appears_in_json()
    {
        var r = Week(Ev("a", At(27, 9), 100, domain: "docs.example.org", 
            title: "API Reference", url: "https://docs.example.org/api"));
        var json = JsonDocument.Parse(ReportJson.Serialize(r)).RootElement;
        var webLinks = json.GetProperty("links").EnumerateArray()
            .First(l => l.GetProperty("platform").GetString() == "docs.example.org");
        var item = webLinks.GetProperty("items")[0];
        Assert.Equal("https://docs.example.org/api", item.GetProperty("url").GetString());
    }

    [Fact]
    public void Social_content_urls_appear_on_items_for_instagram_tiktok_and_facebook()
    {
        var r = Week(
            Ev("ig", At(27, 9), 120, "instagram", "reel", 1, url: "https://www.instagram.com/reel/C8aBcDeFgHi"),
            Ev("tt", At(27, 10), 90, "tiktok", "short_video", 1, url: "https://www.tiktok.com/@alice/video/7301234567890123456"),
            Ev("fb", At(27, 11), 60, "facebook", "reel", 1, url: "https://www.facebook.com/reel/123456789012345"));

        var igItem = Assert.Single(L(r, "instagram").Items);
        Assert.Equal("Reel C8aBcDeFgHi", igItem.Title);
        Assert.Equal("https://www.instagram.com/reel/C8aBcDeFgHi", igItem.Url);
        Assert.Equal(120, igItem.Seconds);
        Assert.Equal(1, igItem.Visits);

        var ttItem = Assert.Single(L(r, "tiktok").Items);
        Assert.Equal("Video 7301234567890123456", ttItem.Title);
        Assert.Equal("https://www.tiktok.com/@alice/video/7301234567890123456", ttItem.Url);
        Assert.Equal(90, ttItem.Seconds);
        Assert.Equal(1, ttItem.Visits);

        var fbItem = Assert.Single(L(r, "facebook").Items);
        Assert.Equal("Reel 123456789012345", fbItem.Title);
        Assert.Equal("https://www.facebook.com/reel/123456789012345", fbItem.Url);
        Assert.Equal(60, fbItem.Seconds);
        Assert.Equal(1, fbItem.Visits);
    }
}
