using System.Text.Json;
using Dla.Agent.Gaps;
using Dla.Agent.Link;
using Dla.Agent.Reports;
using Dla.Agent.Storage;

namespace Dla.Agent.Tests;

/// <summary>
/// "Tracking was off from X to Y": the real gap store and monitor, with a test clock and a fake answer to "is the browser open".
/// No test looks at the programs running on this PC.
/// </summary>
public sealed class TrackingGapTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

    private readonly TempData _temp = new();
    private readonly HashSet<string> _openBrowsers = ["chrome"];
    private readonly List<IDisposable> _disposables = [];
    private DateTimeOffset _now = T0;
    private bool _consent = true;
    private TimeSpan _uptime = TimeSpan.FromDays(1);

    private string Database => Path.Combine(_temp.DataDir, "dla.db");
    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private (TrackingGapMonitor Monitor, AgentState State) Start()
    {
        var state = new AgentState();
        var monitor = new TrackingGapMonitor(TrackingGapStore.Open(Database), () => _consent, state, _openBrowsers.Contains, () => _now, () => _uptime);
        monitor.Start(timer: false);
        _disposables.Add(monitor);
        return (monitor, state);
    }

    private IReadOnlyList<TrackingGap> Gaps()
    {
        using var store = TrackingGapStore.Open(Database);
        return store.Read(T0.AddDays(-2), T0.AddDays(2));
    }

    /// <summary>Lets time pass, with a tick every 15 seconds and, if wanted, a heartbeat every 30.</summary>
    private void Run(TrackingGapMonitor monitor, double until, bool? stopped = null, string browser = "chrome")
    {
        while (_now < At(until))
        {
            _now = _now.AddSeconds(15);
            if (stopped is { } s && (long)(_now - T0).TotalSeconds % 30 == 0) monitor.Heartbeat(browser, s);
            monitor.Tick();
        }
    }

    [Fact]
    public void A_working_extension_leaves_no_gap()
    {
        var (monitor, _) = Start();
        monitor.Heartbeat("chrome", stopped: false);
        Run(monitor, 600, stopped: false);
        Assert.Empty(Gaps());
    }

    [Fact]
    public void Stopped_with_a_code_is_a_gap_from_the_stop_to_the_start()
    {
        var (monitor, _) = Start();
        Run(monitor, 60, stopped: false);
        monitor.Heartbeat("chrome", stopped: true);
        Run(monitor, 360, stopped: true);
        monitor.Heartbeat("chrome", stopped: false);

        var gap = Assert.Single(Gaps());
        Assert.Equal(new TrackingGap(At(60), At(360), GapReason.Stopped, "chrome"), gap);
    }

    [Fact]
    public void A_pause_from_the_tray_is_a_gap()
    {
        var (monitor, state) = Start();
        Run(monitor, 30, stopped: false);
        state.SetTrackingEnabled(false);
        Assert.Equal(new TrackingGap(At(30), null, GapReason.Paused, null), Assert.Single(Gaps()));
        Run(monitor, 330, stopped: false);
        state.SetTrackingEnabled(true);

        Assert.Equal(new TrackingGap(At(30), At(330), GapReason.Paused, null), Assert.Single(Gaps()));
    }

    [Fact]
    public void A_silent_extension_in_an_open_browser_is_a_gap_from_its_last_beat()
    {
        var (monitor, _) = Start();
        Run(monitor, 60, stopped: false);
        Run(monitor, 135);                    // disabled: no more beats, but not yet long enough to say so
        Assert.Empty(Gaps());
        Run(monitor, 600);
        Assert.Equal(new TrackingGap(At(60), null, GapReason.ExtensionSilent, "chrome"), Assert.Single(Gaps()));

        monitor.Heartbeat("chrome", stopped: false);
        Assert.Equal(At(600), Assert.Single(Gaps()).End);
    }

    [Fact]
    public void Removing_the_extension_while_stopped_ends_the_stopped_gap_and_starts_a_silent_one()
    {
        var (monitor, _) = Start();
        monitor.Heartbeat("chrome", stopped: true);
        Run(monitor, 60, stopped: true);
        Run(monitor, 300);

        Assert.Equal(
            [new TrackingGap(T0, At(60), GapReason.Stopped, "chrome"), new TrackingGap(At(60), null, GapReason.ExtensionSilent, "chrome")],
            Gaps());
    }

    [Fact]
    public void A_closed_browser_is_not_a_gap()
    {
        var (monitor, _) = Start();
        Run(monitor, 60, stopped: false);
        _openBrowsers.Clear();
        Run(monitor, 900);
        Assert.Empty(Gaps());
    }

    [Fact]
    public void A_browser_opened_again_gets_the_same_two_minutes_to_answer()
    {
        var (monitor, _) = Start();
        Run(monitor, 60, stopped: false);
        _openBrowsers.Clear();
        Run(monitor, 3600);
        _openBrowsers.Add("chrome");
        Run(monitor, 3720);
        Assert.Empty(Gaps());
        Run(monitor, 3900);
        Assert.Equal(At(3615), Assert.Single(Gaps()).Start);   // from when it was first seen open, not from last hour's beat
    }

    [Fact]
    public void A_browser_whose_extension_never_answered_is_never_watched()
    {
        _openBrowsers.Add("edge");
        var (monitor, _) = Start();
        Run(monitor, 900, stopped: false);
        Assert.Empty(Gaps());
    }

    [Fact]
    public void Waking_from_sleep_is_not_a_silent_extension()
    {
        var (monitor, _) = Start();
        Run(monitor, 60, stopped: false);
        _now = At(30_000);                    // the PC slept
        monitor.Tick();
        Run(monitor, 30_090);
        Assert.Empty(Gaps());
    }

    [Fact]
    public void Quit_from_the_tray_is_a_gap_until_the_program_starts_again()
    {
        var (first, _) = Start();
        Run(first, 60, stopped: false);
        first.NoteQuit();
        first.Dispose();

        _openBrowsers.Clear();
        _now = At(7200);
        Start();

        Assert.Equal(new TrackingGap(At(60), At(7200), GapReason.AppQuit, null), Assert.Single(Gaps()));
    }

    [Fact]
    public void A_logoff_or_shutdown_leaves_no_gap_and_closes_what_was_open()
    {
        var (first, state) = Start();
        Run(first, 30, stopped: false);
        state.SetTrackingEnabled(false);
        Run(first, 90, stopped: false);
        first.Dispose();

        _now = At(40_000);
        Start();

        Assert.Equal(new TrackingGap(At(30), At(90), GapReason.Paused, null), Assert.Single(Gaps()));
    }

    [Fact]
    public void A_program_ended_by_force_is_a_gap_if_the_PC_was_not_restarted()
    {
        var (first, _) = Start();
        Run(first, 60, stopped: false);       // never disposed: no goodbye
        _now = At(660);
        _openBrowsers.Clear();
        Start();

        Assert.Equal(new TrackingGap(At(60), At(660), GapReason.AppStopped, null), Assert.Single(Gaps()));
    }

    [Fact]
    public void A_crash_is_a_gap_although_the_cleanup_still_runs()
    {
        var (first, _) = Start();
        Run(first, 60, stopped: false);
        first.NoteCrash();
        first.Dispose();
        _now = At(660);
        _openBrowsers.Clear();
        Start();

        Assert.Equal(new TrackingGap(At(60), At(660), GapReason.AppStopped, null), Assert.Single(Gaps()));
    }

    [Fact]
    public void A_PC_that_was_switched_off_is_not_reported_as_the_program_being_stopped()
    {
        var (first, _) = Start();
        Run(first, 60, stopped: false);
        _now = At(660);
        _uptime = TimeSpan.FromSeconds(30);   // started since the program was last alive
        _openBrowsers.Clear();
        Start();
        Assert.Empty(Gaps());
    }

    [Fact]
    public void Without_consent_nothing_is_recorded()
    {
        _consent = false;
        var (monitor, state) = Start();
        monitor.Heartbeat("chrome", stopped: true);
        state.SetTrackingEnabled(false);
        Run(monitor, 600);
        monitor.NoteQuit();
        Assert.Empty(Gaps());
    }

    [Fact]
    public void Withdrawing_consent_ends_the_open_gap()
    {
        var (monitor, _) = Start();
        monitor.Heartbeat("chrome", stopped: true);
        Run(monitor, 60, stopped: true);
        _consent = false;
        Run(monitor, 600, stopped: true);
        Assert.Equal(At(75), Assert.Single(Gaps()).End);
    }

    [Fact]
    public void Gaps_are_deleted_after_thirty_days()
    {
        using var store = TrackingGapStore.Open(Database);
        store.Add(GapReason.Paused, "", T0.AddDays(-31), T0.AddDays(-31).AddMinutes(5));
        store.Add(GapReason.Paused, "", T0.AddDays(-29), T0.AddDays(-29).AddMinutes(5));
        store.Prune(T0);
        Assert.Single(store.Read(T0.AddDays(-60), T0));
    }

    [Fact]
    public void The_gap_tables_leave_the_event_database_usable_by_an_older_copy()
    {
        using (var events = SqliteEventStore.Open(Database)) { }
        using (var gaps = TrackingGapStore.Open(Database)) gaps.Add(GapReason.Paused, "", T0, At(60));
        using var again = SqliteEventStore.Open(Database);   // same schema version, so it opens
        Assert.Equal(5, SqliteEventStore.SchemaVersion);
        Assert.Equal(0, again.Count());
    }

    // ---- reports -----------------------------------------------------------------------------------------------------

    [Fact]
    public void The_dashboard_shows_the_gaps_of_the_day_cut_to_the_day()
    {
        using var events = SqliteEventStore.Open(Database);
        using var gaps = TrackingGapStore.Open(Database);
        gaps.Add(GapReason.Paused, "", T0.AddHours(-12), T0.AddHours(-8));      // 21:00 the day before until 01:00
        gaps.Add(GapReason.Stopped, "chrome", T0.AddDays(-3), T0.AddDays(-3).AddMinutes(1));
        gaps.Begin(GapReason.ExtensionSilent, "chrome", T0);
        var generator = new ReportGenerator(events, TimeZoneInfo.Utc, () => At(3600), gaps);

        var shown = DashboardToday.From(generator.GetTodayReport()).TrackingGaps!;
        var midnight = new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(
            [new TrackingGap(midnight, T0.AddHours(-8), GapReason.Paused, null), new TrackingGap(T0, null, GapReason.ExtensionSilent, "chrome")],
            shown);

        using var json = JsonDocument.Parse(ReportJson.Serialize(DashboardToday.From(generator.GetTodayReport())));
        var first = json.RootElement.GetProperty("trackingGaps")[0];
        Assert.Equal(["start", "end", "reason", "browser"], first.EnumerateObject().Select(p => p.Name));
        Assert.Equal("paused", first.GetProperty("reason").GetString());
    }

    // ---- the heartbeat route -----------------------------------------------------------------------------------------

    private sealed class Beats : IHeartbeatSink
    {
        public List<(string Browser, bool Stopped)> Heard { get; } = [];
        public void Heartbeat(string browser, bool stopped) => Heard.Add((browser, stopped));
    }

    private static StatusAnswer Post(Beats beats, string body, AgentStatus? status = null, string? origin = "ORIGIN")
    {
        const int port = 49721;
        var raw = LinkTestData.Request(port, "POST", "/extension-state", origin: origin);
        return LocalStatusLink.Evaluate(
            raw[..raw.IndexOf("\r\n\r\n", StringComparison.Ordinal)],
            LinkTestData.Config(port, LinkTestData.ChromeId),
            new FixedStatus(status ?? new AgentStatus(true, true, 4)),
            body,
            heartbeat: beats);
    }

    [Fact]
    public void A_heartbeat_is_accepted_from_the_extension_and_also_while_paused()
    {
        var beats = new Beats();
        Assert.Equal(200, Post(beats, """{"state":"on","browser":"chrome"}""").Status);
        Assert.Equal(200, Post(beats, """{"state":"off","browser":"edge"}""", new AgentStatus(false, false, 4)).Status);
        Assert.Equal([("chrome", false), ("edge", true)], beats.Heard);
    }

    [Fact]
    public void A_heartbeat_is_refused_without_consent_or_from_anyone_else()
    {
        var beats = new Beats();
        Assert.Equal(403, Post(beats, """{"state":"on","browser":"chrome"}""", new AgentStatus(false, false, 0)).Status);
        Assert.Equal(403, Post(beats, """{"state":"on","browser":"chrome"}""", origin: "https://evil.example").Status);
        Assert.Equal(403, Post(beats, """{"state":"on","browser":"chrome"}""", origin: null).Status);
        Assert.Empty(beats.Heard);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"state":"maybe","browser":"chrome"}""")]
    [InlineData("""{"state":"on","browser":"firefox"}""")]
    [InlineData("""{"state":"on"}""")]
    [InlineData("""{"state":"on","browser":"chrome","url":"https://example.com"}""")]
    [InlineData("""["on","chrome"]""")]
    public void A_heartbeat_holds_two_words_and_nothing_else(string body)
    {
        var beats = new Beats();
        Assert.Equal(400, Post(beats, body).Status);
        Assert.Empty(beats.Heard);
    }
}
