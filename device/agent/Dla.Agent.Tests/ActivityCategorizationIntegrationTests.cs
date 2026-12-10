using System.Text.Json;
using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Classification;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Model;
using Dla.Agent.Activity.Ocr;
using Dla.Agent.Activity.Privacy;
using Dla.Agent.Activity.Tracking;
using Dla.Agent.Consent;
using Dla.Agent.Link;
using Dla.Agent.Reports;
using Dla.Agent.Storage;
using Dla.Agent.Tray;

namespace Dla.Agent.Tests;

public sealed class ActivityCategorizationIntegrationTests : IDisposable
{
    private readonly TempData _temp = new();
    private readonly DateTimeOffset _t0 = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    // ── Classification Engine Tests ──────────────────────────────────────────

    [Theory]
    [InlineData("anki", ActivityCategory.Education)]
    [InlineData("code", ActivityCategory.WorkAndProductivity)]
    [InlineData("vlc", ActivityCategory.Entertainment)]
    [InlineData("spotify", ActivityCategory.Entertainment)]
    [InlineData("discord", ActivityCategory.Communication)]
    [InlineData("slack", ActivityCategory.Communication)]
    [InlineData("steam", ActivityCategory.Gaming)]
    public void Dedicated_apps_classify_without_ocr(string processName, ActivityCategory expected)
    {
        var classifier = new ActivityClassifier();
        var result = classifier.Classify(processName, ocrResult: null, hasMedia: false);

        Assert.Equal(expected, result.Category);
        Assert.Equal(EvidenceState.Moderate, result.EvidenceState);
        Assert.Equal(ActivityStatus.Classified, result.Status);
        Assert.Equal(ActivityMethod.Rules, result.Method);
    }

    [Theory]
    [InlineData("Coursera Machine Learning Lecture Syllabus", ActivityCategory.Education)]
    [InlineData("GitHub Pull Request Review Documentation", ActivityCategory.WorkAndProductivity)]
    [InlineData("Netflix Episode 4 Season 2 Trailer", ActivityCategory.Entertainment)]
    [InlineData("Instagram Reels Followers For You", ActivityCategory.SocialMedia)]
    [InlineData("BBC News Breaking News Headline", ActivityCategory.NewsAndInformation)]
    [InlineData("Microsoft Teams Join Call Direct Message", ActivityCategory.Communication)]
    [InlineData("Steam Matchmaking Leaderboard Achievement", ActivityCategory.Gaming)]
    [InlineData("Amazon Add to Cart Checkout Order Summary", ActivityCategory.Shopping)]
    public void Browser_with_transient_ocr_classifies_all_eight_active_categories(string ocrText, ActivityCategory expected)
    {
        var classifier = new ActivityClassifier();
        using var ocr = new OcrResult(ocrText);

        var result = classifier.Classify("chrome", ocr, hasMedia: false);

        Assert.Equal(expected, result.Category);
        Assert.Equal(EvidenceState.Strong, result.EvidenceState);
        Assert.Equal(ActivityStatus.Classified, result.Status);
        Assert.Equal(ActivityMethod.Rules, result.Method);
    }

    [Fact]
    public void Conflicting_ocr_signals_across_categories_yield_uncertain_other()
    {
        var classifier = new ActivityClassifier();
        using var ocr = new OcrResult("Coursera lecture vs Netflix trailer");

        var result = classifier.Classify("msedge", ocr, hasMedia: false);

        Assert.Equal(ActivityCategory.OtherUnknown, result.Category);
        Assert.Equal(EvidenceState.Conflicting, result.EvidenceState);
        Assert.Equal(ActivityStatus.Uncertain, result.Status);
    }

    [Fact]
    public void Browser_with_active_media_and_no_ocr_infers_entertainment()
    {
        var classifier = new ActivityClassifier();
        var result = classifier.Classify("firefox", ocrResult: null, hasMedia: true);

        Assert.Equal(ActivityCategory.Entertainment, result.Category);
        Assert.Equal(EvidenceState.Weak, result.EvidenceState);
        Assert.Equal(ActivityStatus.Inferred, result.Status);
    }

    [Fact]
    public void Unknown_app_with_no_signals_falls_back_to_other_unknown_missing()
    {
        var classifier = new ActivityClassifier();
        var result = classifier.Classify("customtool", ocrResult: null, hasMedia: false);

        Assert.Equal(ActivityCategory.OtherUnknown, result.Category);
        Assert.Equal(EvidenceState.Missing, result.EvidenceState);
        Assert.Equal(ActivityStatus.Uncertain, result.Status);
    }

    // ── Coordinator + In-Memory Classification + Recorder Integration ────────

    private sealed class StubDetector : IForegroundWindowDetector
    {
        public string? Process { get; set; } = "chrome";
        public int? Pid { get; set; } = 100;
        public bool TryGetForegroundProcess(out string? processName, out int? processId)
        {
            processName = Process;
            processId = Pid;
            return Process is not null;
        }
    }

    private sealed class StubVetoGate : IPrivacyVetoGate
    {
        public PrivacyVetoResult Result { get; set; } = new(true, PrivacyVetoReason.Allowed);
        public PrivacyVetoResult Evaluate(string? processName) => Result;
        public void Dispose() { }
    }

    private sealed class StubCapture : IScreenCaptureService
    {
        public bool TryCaptureForegroundWindow(out CapturedFrame? frame, CancellationToken cancellationToken = default)
            => TryCaptureForegroundWindow(null, null, out frame, cancellationToken);

        public bool TryCaptureForegroundWindow(string? expectedProcessName, int? expectedProcessId, out CapturedFrame? frame, CancellationToken cancellationToken = default)
        {
            frame = new CapturedFrame(2, 2, new byte[16]);
            return true;
        }

        public bool TryCaptureWindow(IntPtr windowHandle, out CapturedFrame? frame, CancellationToken cancellationToken = default)
        {
            frame = null;
            return false;
        }

        public void Dispose() { }
    }

    private sealed class StubOcr : IOcrService
    {
        public string? NextText { get; set; }
        public OcrResult? LastResult { get; private set; }

        public Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            if (frame.IsDisposed) throw new ObjectDisposedException(nameof(frame));
            LastResult = NextText is null ? null : new OcrResult(NextText);
            return Task.FromResult(LastResult);
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task Coordinator_classifies_in_memory_before_disposing_ocr_and_persists_periods()
    {
        Directory.CreateDirectory(_temp.DataDir);
        using var store = SqliteEventStore.Open(Path.Combine(_temp.DataDir, "dla.db"), () => _t0);
        var detector = new StubDetector();
        var veto = new StubVetoGate();
        var monitor = new ForegroundMonitor(detector, veto);
        var capture = new StubCapture();
        var ocr = new StubOcr { NextText = "Coursera Assignment Textbook" };
        var classifier = new ActivityClassifier();

        using var coordinator = new ActivityCaptureCoordinator(
            monitor,
            veto,
            capture,
            ocr,
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(10)),
            classifier: classifier);

        using var recorder = new ActivityPeriodRecorder(store, classifier, maxGap: TimeSpan.FromSeconds(10));
        recorder.Attach(monitor, coordinator);
        coordinator.Start();

        var allowed = new PrivacyVetoResult(true, PrivacyVetoReason.Allowed);

        // 1. Chrome starts at T=0, dwell finishes at T=1s with Education OCR
        var fg0 = new ForegroundObservation(_t0, "chrome", 100, allowed);
        var fg1 = new ForegroundObservation(_t0.AddSeconds(1), "chrome", 100, allowed);
        recorder.OnForegroundObservation(fg0);
        await coordinator.ProcessObservationAsync(fg0);
        recorder.OnForegroundObservation(fg1);
        await coordinator.ProcessObservationAsync(fg1);

        Assert.NotNull(ocr.LastResult);
        Assert.True(ocr.LastResult!.IsDisposed); // OCR text is disposed immediately after classification

        // 2. Same browser switches tab to Shopping OCR at T=3s -> splits period cleanly
        ocr.NextText = "Amazon Add to Cart Checkout";
        var fg2 = new ForegroundObservation(_t0.AddSeconds(3), "chrome", 100, allowed);
        recorder.OnForegroundObservation(fg2);
        await coordinator.ProcessObservationAsync(fg2);

        // 3. Switch to excluded app at T=5s -> records Privacy Policy A excluded period until T=8s
        var excludedVeto = new PrivacyVetoResult(false, PrivacyVetoReason.ExcludedApplication);
        recorder.OnForegroundObservation(new ForegroundObservation(_t0.AddSeconds(5), null, null, excludedVeto));
        recorder.OnForegroundObservation(new ForegroundObservation(_t0.AddSeconds(8), null, null, new PrivacyVetoResult(false, PrivacyVetoReason.SessionLocked)));

        var periods = store.ReadActivityPeriods();
        Assert.Equal(3, periods.Count);

        Assert.Equal(ActivityCategory.Education, periods[0].Category);
        Assert.Equal(3.0, periods[0].DurationSeconds);
        Assert.Equal("chrome", periods[0].Signals.AppProcess);
        Assert.Equal(EvidenceState.Strong, periods[0].EvidenceState);

        Assert.Equal(ActivityCategory.Shopping, periods[1].Category);
        Assert.Equal(2.0, periods[1].DurationSeconds);
        Assert.Equal("chrome", periods[1].Signals.AppProcess);

        Assert.Equal(ActivityStatus.Excluded, periods[2].Status);
        Assert.Equal(ActivityCategory.OtherUnknown, periods[2].Category);
        Assert.Equal(EvidenceState.Missing, periods[2].EvidenceState);
        Assert.Null(periods[2].Signals.AppProcess);
        Assert.False(periods[2].Signals.HasMedia);
        Assert.Equal(3.0, periods[2].DurationSeconds);
    }

    // ── AgentHost Lifecycle Tests ────────────────────────────────────────────

    [Fact]
    public void AgentHost_starts_activity_pipeline_only_after_consent_and_disposes_on_stop()
    {
        var gate = new FakeGate { HasConsent = false };
        var pipelineStarted = 0;
        var pipelineDisposed = 0;
        var dummyPipeline = new CallbackDisposable(() => pipelineDisposed++);

        using var host = new AgentHost(
            gate,
            () => new FakeTray(),
            createActivityPipeline: () => { pipelineStarted++; return dummyPipeline; });

        Assert.False(host.TryStart());
        Assert.Equal(0, pipelineStarted);
        Assert.Null(host.ActivityPipeline);

        gate.HasConsent = true;
        Assert.True(host.TryStart());
        Assert.Equal(1, pipelineStarted);
        Assert.Same(dummyPipeline, host.ActivityPipeline);

        host.Stop();
        Assert.Equal(1, pipelineDisposed);
        Assert.Null(host.ActivityPipeline);
    }

    private sealed class CallbackDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    // ── Reports & LocalStatusLink Integration Tests ──────────────────────────

    [Fact]
    public void Reports_and_today_dashboard_expose_activity_periods_separately_from_website_totals()
    {
        Directory.CreateDirectory(_temp.DataDir);
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        using var store = SqliteEventStore.Open(Path.Combine(_temp.DataDir, "dla.db"), () => now);

        // One 120s YouTube browser event + two activity periods (600s Work, 180s Excluded)
        store.Append([ReportTests.Ev("web-1", now.AddHours(-2), 120, "youtube", "video", 1, title: "Intro")]);
        store.AppendActivityPeriods([
            new ActivityPeriod(
                "act-11111111-1111-1111-1111-111111111111",
                now.AddHours(-1),
                now.AddHours(-1).AddSeconds(600),
                600,
                ActivityCategory.WorkAndProductivity,
                EvidenceState.Strong,
                ActivityStatus.Classified,
                ActivityMethod.Rules,
                new ActivitySignals("code", false)),
            ActivityPeriod.CreateExcluded(
                "act-22222222-2222-2222-2222-222222222222",
                now.AddMinutes(-30),
                now.AddMinutes(-27)),
        ]);

        var service = new ReportService(new ReportGenerator(store, TimeZoneInfo.Utc, () => now));
        var dash = service.GetTodayDashboard();
        var week = service.GetCurrentWeeklyReport();

        // Website total remains strictly 120s; Activity total is strictly separate (780s).
        Assert.Equal(120, dash.TotalSeconds);
        Assert.NotNull(dash.Activity);
        Assert.Equal(780, dash.Activity!.TotalSeconds);
        Assert.Equal(2, dash.Activity.PeriodCount);
        Assert.Equal(1, dash.Activity.ExcludedCount);
        Assert.Equal(180, dash.Activity.ExcludedSeconds);
        Assert.Equal("Work & Productivity", dash.Activity.Categories[0].Category);

        Assert.Equal(120, week.TotalSeconds);
        Assert.NotNull(week.Activity);
        Assert.Equal(780, week.Activity!.TotalSeconds);

        // Verify LocalStatusLink /dashboard/today JSON includes activity and scrubs excluded appProcess
        var ui = UiAccess.Create(_temp.DataDir);
        Assert.NotNull(ui);
        var header = $"GET /dashboard/today HTTP/1.1\r\nHost: 127.0.0.1:49721\r\n{UiAccess.TokenHeader}: {ui!.Token}";
        var answer = LocalStatusLink.Evaluate(
            header,
            LinkTestData.Config(49721, LinkTestData.ChromeId),
            new FixedStatus(new AgentStatus(true, true, 2)),
            reports: service,
            ui: ui);

        Assert.Equal(200, answer.Status);
        using var doc = JsonDocument.Parse(answer.Json!);
        var activityJson = doc.RootElement.GetProperty("activity");
        Assert.Equal(780, activityJson.GetProperty("totalSeconds").GetDouble());
        Assert.Equal(2, activityJson.GetProperty("periodCount").GetInt32());

        var excludedItem = activityJson.GetProperty("periods").EnumerateArray().First(p => p.GetProperty("status").GetString() == "excluded");
        Assert.Equal("Other / Unknown", excludedItem.GetProperty("category").GetString());
        Assert.Equal(JsonValueKind.Null, excludedItem.GetProperty("appProcess").ValueKind);
        Assert.False(excludedItem.GetProperty("hasMedia").GetBoolean());
    }
}
