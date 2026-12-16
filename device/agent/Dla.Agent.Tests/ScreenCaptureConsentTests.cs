using System.Text;
using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Classification;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Model;
using Dla.Agent.Activity.Ocr;
using Dla.Agent.Activity.Privacy;
using Dla.Agent.Activity.Tracking;
using Dla.Agent.Consent;
using Dla.Agent.Storage;

namespace Dla.Agent.Tests;

/// <summary>
/// The privacy promises made by the consent screen, checked with the REAL consent file, privacy gate, exclusion list, coordinator,
/// classifier, recorder and database. Only the screenshot and the text recognition are fakes: no test ever reads the real screen.
/// </summary>
public sealed class ScreenCaptureConsentTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private const string ScreenText = "Coursera lecture CANARY-7f3a9c secret-password-hunter2";

    private readonly TempData _temp = new();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private sealed class Detector : IForegroundWindowDetector
    {
        public bool TryGetForegroundProcess(out string? processName, out int? processId)
        {
            processName = "chrome";
            processId = 100;
            return true;
        }
    }

    private sealed class Unlocked : ISessionLockMonitor
    {
        public SessionLockState State => SessionLockState.Unlocked;
        public event Action<SessionLockState>? StateChanged { add { } remove { } }
        public SessionLockState VerifyState() => SessionLockState.Unlocked;
        public void Dispose() { }
    }

    private sealed class CountingCapture : IScreenCaptureService
    {
        public int Screenshots { get; private set; }

        public bool TryCaptureForegroundWindow(out CapturedFrame? frame, CancellationToken cancellationToken = default)
            => TryCaptureForegroundWindow(null, null, out frame, cancellationToken);

        public bool TryCaptureForegroundWindow(string? expectedProcessName, int? expectedProcessId, out CapturedFrame? frame, CancellationToken cancellationToken = default)
        {
            Screenshots++;
            frame = new CapturedFrame(2, 2, new byte[16]);
            return true;
        }

        public bool TryCaptureWindow(IntPtr windowHandle, out CapturedFrame? frame, CancellationToken cancellationToken = default)
            => TryCaptureForegroundWindow(out frame, cancellationToken);

        public void Dispose() { }
    }

    private sealed class FakeOcr : IOcrService
    {
        public Action? WhileReading { get; set; }

        public Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            WhileReading?.Invoke();
            return Task.FromResult<OcrResult?>(new OcrResult(ScreenText));
        }

        public void Dispose() { }
    }

    /// <summary>The capture pipeline as ActivityPipeline builds it, driven by hand instead of by a timer.</summary>
    private sealed class Rig : IDisposable
    {
        public ConsentStore Consent { get; }
        public AgentState State { get; } = new();
        public CountingCapture Capture { get; } = new();
        public FakeOcr Ocr { get; } = new();
        public SqliteEventStore Store { get; }
        public List<ActivityCaptureObservation> Results { get; } = [];

        private readonly PrivacyVetoGate _gate;
        private readonly ActivityCaptureCoordinator _coordinator;
        private readonly ActivityPeriodRecorder _recorder;
        private DateTimeOffset _now = T0;

        public Rig(string dataDir, IAgentLog? log = null)
        {
            Directory.CreateDirectory(dataDir);
            Consent = new ConsentStore(dataDir);
            Store = SqliteEventStore.Open(Path.Combine(dataDir, "dla.db"), () => T0, log);
            _gate = new PrivacyVetoGate(new FileConsentGate(Consent), State, new Unlocked(), new ExcludedAppPolicy(dataDir, log));
            var monitor = new ForegroundMonitor(new Detector(), _gate, log);
            var classifier = new ActivityClassifier();
            _coordinator = new ActivityCaptureCoordinator(monitor, _gate, Capture, Ocr,
                new CaptureSamplingOptions(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(10)),
                log, classifier);
            _recorder = new ActivityPeriodRecorder(Store, classifier, maxGap: TimeSpan.FromSeconds(10), log: log);
            _recorder.Attach(monitor, _coordinator);
            _coordinator.ObservationCaptured += Results.Add;
            _coordinator.Start();
        }

        /// <summary>One poll per second with "chrome" in front, exactly as the foreground monitor reports it.</summary>
        public async Task Poll(int times)
        {
            for (var i = 0; i < times; i++)
            {
                var veto = _gate.Evaluate("chrome");
                var seen = new ForegroundObservation(_now, veto.IsAllowed ? "chrome" : null, veto.IsAllowed ? 100 : null, veto);
                _recorder.OnForegroundObservation(seen);
                await _coordinator.ProcessObservationAsync(seen);
                _now = _now.AddSeconds(1);
            }
        }

        public IReadOnlyList<ActivityPeriod> Periods()
        {
            _recorder.Flush(_now);
            return Store.ReadActivityPeriods();
        }

        public void Dispose()
        {
            _coordinator.Dispose();
            _recorder.Dispose();
            _gate.Dispose();
            Store.Dispose();
        }
    }

    [Theory]
    [InlineData(null)]                                                                     // never accepted anything
    [InlineData("""{ "consentVersion": 1, "acceptedAtUtc": "2026-10-29T17:39:30Z" }""")]
    [InlineData("""{ "consentVersion": 2, "acceptedAtUtc": "2026-11-05T10:00:00Z" }""")]   // accepted the text that promised "No screenshots"
    [InlineData("""{ "consentVersion": 4, "acceptedAtUtc": "2026-12-14T10:00:00Z" }""")]   // accepted the text with a code-free pause and Quit
    public async Task Capture_does_not_start_without_consent_to_the_new_text(string? savedConsent)
    {
        if (savedConsent is not null) _temp.WriteConsentFile(savedConsent);
        using var rig = new Rig(_temp.DataDir);
        var pipelines = 0;
        using var host = new AgentHost(
            new FileConsentGate(rig.Consent),
            () => new FakeTray(),
            createActivityPipeline: () => { pipelines++; return null; });

        Assert.False(host.TryStart());
        await rig.Poll(5);

        Assert.Equal(0, pipelines);
        Assert.Equal(0, rig.Capture.Screenshots);
        Assert.Empty(rig.Periods());

        rig.Consent.SaveAcceptance(T0);          // the user presses Accept on the new text

        Assert.True(host.TryStart());
        await rig.Poll(3);
        Assert.Equal(1, pipelines);
        Assert.True(rig.Capture.Screenshots > 0);
    }

    [Fact]
    public async Task A_verified_stop_pauses_capture_and_a_verified_start_resumes_it()
    {
        using var rig = new Rig(_temp.DataDir);
        using var server = new TestSigner();
        var sw = new Dla.Agent.Switch.TrackingSwitch(_temp.DataDir, rig.State, publicKey: server.PublicKey);
        sw.Load();
        rig.Consent.SaveAcceptance(T0);
        await rig.Poll(3);
        var before = rig.Capture.Screenshots;
        Assert.True(before > 0);

        var stop = server.Sign(on: false, 1000);
        sw.Apply(stop.Payload, stop.Signature);
        await rig.Poll(5);
        Assert.Equal(before, rig.Capture.Screenshots);

        using var forger = new TestSigner();
        var forged = forger.Sign(on: true, 2000);
        sw.Apply(forged.Payload, forged.Signature);
        await rig.Poll(3);
        Assert.Equal(before, rig.Capture.Screenshots);

        var start = server.Sign(on: true, 3000);
        sw.Apply(start.Payload, start.Signature);
        await rig.Poll(3);
        Assert.True(rig.Capture.Screenshots > before);
    }

    [Fact]
    public async Task A_verified_start_never_captures_without_consent()
    {
        using var rig = new Rig(_temp.DataDir);
        using var server = new TestSigner();
        var sw = new Dla.Agent.Switch.TrackingSwitch(_temp.DataDir, rig.State, publicKey: server.PublicKey);
        var start = server.Sign(on: true, 1000);
        sw.Apply(start.Payload, start.Signature);

        await rig.Poll(5);

        Assert.Equal(0, rig.Capture.Screenshots);
        Assert.Empty(rig.Periods());
    }

    [Fact]
    public async Task Switching_off_stops_screenshots_at_once_and_switching_on_allows_them_again()
    {
        using var rig = new Rig(_temp.DataDir);
        rig.Consent.SaveAcceptance(T0);
        await rig.Poll(3);
        var before = rig.Capture.Screenshots;
        Assert.True(before > 0);

        rig.State.SetTrackingEnabled(false);
        await rig.Poll(5);
        Assert.Equal(before, rig.Capture.Screenshots);

        rig.State.SetTrackingEnabled(true);
        await rig.Poll(3);
        Assert.True(rig.Capture.Screenshots > before);
    }

    [Fact]
    public async Task Withdrawing_consent_stops_screenshots_at_once()
    {
        using var rig = new Rig(_temp.DataDir);
        rig.Consent.SaveAcceptance(T0);
        await rig.Poll(3);
        var before = rig.Capture.Screenshots;
        Assert.True(before > 0);

        File.Delete(rig.Consent.FilePath);
        await rig.Poll(5);

        Assert.Equal(before, rig.Capture.Screenshots);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("withdraw")]
    public async Task A_screenshot_still_being_read_when_the_user_stops_is_thrown_away(string how)
    {
        using var rig = new Rig(_temp.DataDir);
        rig.Consent.SaveAcceptance(T0);
        rig.Ocr.WhileReading = () =>
        {
            if (how == "pause") rig.State.SetTrackingEnabled(false);
            else File.Delete(rig.Consent.FilePath);
        };

        await rig.Poll(2);

        Assert.Equal(1, rig.Capture.Screenshots);
        Assert.All(rig.Results, r => Assert.Null(r.Classification));
        Assert.DoesNotContain(rig.Periods(), p => p.Category == ActivityCategory.Education);   // what the screen said left no trace
    }

    [Fact]
    public async Task An_excluded_program_is_never_screenshotted_and_its_name_is_not_stored()
    {
        _temp.WriteFile(ExcludedAppPolicy.FileName, """{ "excludedProcesses": [ "chrome" ] }""");
        using var rig = new Rig(_temp.DataDir);
        rig.Consent.SaveAcceptance(T0);

        await rig.Poll(5);

        Assert.Equal(0, rig.Capture.Screenshots);
        var period = Assert.Single(rig.Periods());
        Assert.Equal(ActivityStatus.Excluded, period.Status);
        Assert.Null(period.Signals.AppProcess);
    }

    [Fact]
    public async Task The_text_read_from_the_screen_is_never_written_to_the_database_the_log_or_any_other_file()
    {
        var log = new FileAgentLog(_temp.DataDir);
        using (var rig = new Rig(_temp.DataDir, log))
        {
            rig.Consent.SaveAcceptance(T0);
            await rig.Poll(5);
            var period = Assert.Single(rig.Periods());
            Assert.Equal(ActivityCategory.Education, period.Category);       // the text really was read and used
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var files = Directory.GetFiles(_temp.Root, "*", SearchOption.AllDirectories);
        Assert.Contains(files, f => f.EndsWith("dla.db", StringComparison.Ordinal));
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var secret in new[] { "CANARY-7f3a9c", "hunter2", "lecture" })
            {
                Assert.True(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) < 0, $"'{secret}' found in {Path.GetFileName(file)}");
                Assert.True(bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(secret)) < 0, $"'{secret}' found in {Path.GetFileName(file)}");
            }
        }
    }
}
