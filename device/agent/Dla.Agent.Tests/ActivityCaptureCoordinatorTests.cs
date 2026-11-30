using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Ocr;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for <see cref="ActivityCaptureCoordinator"/>.
/// Verifies lifecycle, privacy gating, stability tracking, sampling interval enforcement,
/// frame and OCR memory disposal, concurrency isolation, and cancellation behavior.
/// All tests use isolated fake dependencies with no screen hardware or real OCR required.
/// </summary>
public sealed class ActivityCaptureCoordinatorTests
{
    // ── Test Doubles ─────────────────────────────────────────────────────────

    private sealed class FakeCaptureService : IScreenCaptureService
    {
        public bool ReturnSuccess { get; set; } = true;
        public CapturedFrame? FrameToReturn { get; set; }
        public int TryCaptureForegroundCount { get; private set; }
        public string? LastExpectedProcessName { get; private set; }
        public int? LastExpectedProcessId { get; private set; }
        public bool Disposed { get; private set; }

        public bool TryCaptureForegroundWindow(out CapturedFrame? frame, CancellationToken cancellationToken = default)
            => TryCaptureForegroundWindow(null, null, out frame, cancellationToken);

        public bool TryCaptureForegroundWindow(string? expectedProcessName, int? expectedProcessId, out CapturedFrame? frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryCaptureForegroundCount++;
            LastExpectedProcessName = expectedProcessName;
            LastExpectedProcessId = expectedProcessId;

            if (ReturnSuccess && FrameToReturn != null)
            {
                frame = FrameToReturn;
                return true;
            }

            if (ReturnSuccess)
            {
                // Create a 4x4 default frame
                var buffer = new byte[64];
                frame = new CapturedFrame(4, 4, buffer);
                return true;
            }

            frame = null;
            return false;
        }

        public bool TryCaptureWindow(IntPtr windowHandle, out CapturedFrame? frame, CancellationToken cancellationToken = default)
        {
            return TryCaptureForegroundWindow(out frame, cancellationToken);
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeOcrService : IOcrService
    {
        public OcrResult? ResultToReturn { get; set; }
        public bool ThrowException { get; set; }
        public int RecognizeCount { get; private set; }
        public int DelayMs { get; set; }
        public Func<CapturedFrame, CancellationToken, Task<OcrResult?>>? RecognizeOverrideAsync { get; set; }
        public bool Disposed { get; private set; }

        public async Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (frame.IsDisposed)
                throw new ObjectDisposedException(nameof(frame), "Cannot OCR a disposed frame.");

            cancellationToken.ThrowIfCancellationRequested();
            RecognizeCount++;

            if (RecognizeOverrideAsync != null)
                return await RecognizeOverrideAsync(frame, cancellationToken);

            if (DelayMs > 0)
                await Task.Delay(DelayMs, cancellationToken);

            if (ThrowException)
                throw new InvalidOperationException("Simulated OCR failure");

            return ResultToReturn;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeVetoGate : IPrivacyVetoGate
    {
        public bool IsAllowed { get; set; } = true;
        public PrivacyVetoReason Reason { get; set; } = PrivacyVetoReason.Allowed;
        public int EvaluateCount { get; private set; }
        public string? LastEvaluatedProcess { get; private set; }

        public PrivacyVetoResult Evaluate(string? processName)
        {
            EvaluateCount++;
            LastEvaluatedProcess = processName;
            return new PrivacyVetoResult(IsAllowed, Reason);
        }

        public void Dispose() { }
    }

    private sealed class FakeDetector : IForegroundWindowDetector
    {
        public string? ProcessName { get; set; } = "notepad";
        public int? ProcessId { get; set; } = 1234;
        public bool Returns { get; set; } = true;

        public bool TryGetForegroundProcess(out string? processName, out int? processId)
        {
            processName = ProcessName;
            processId = ProcessId;
            return Returns;
        }
    }

    private sealed class TestAgentLog : IAgentLog
    {
        public List<string> Lines { get; } = new();
        public void Write(string message) => Lines.Add(message);
    }

    // ── Factory Helper ───────────────────────────────────────────────────────

    private static (
        ActivityCaptureCoordinator coordinator,
        ForegroundMonitor monitor,
        FakeVetoGate vetoGate,
        FakeCaptureService captureService,
        FakeOcrService ocrService,
        TestAgentLog log,
        List<ActivityCaptureObservation> emitted)
        CreateTestHarness(CaptureSamplingOptions? options = null)
    {
        var detector = new FakeDetector();
        var vetoGate = new FakeVetoGate();
        var log = new TestAgentLog();
        var monitor = new ForegroundMonitor(detector, vetoGate, log);
        var captureService = new FakeCaptureService();
        var ocrService = new FakeOcrService();
        var emitted = new List<ActivityCaptureObservation>();

        var coordinator = new ActivityCaptureCoordinator(
            monitor,
            vetoGate,
            captureService,
            ocrService,
            options: options ?? new CaptureSamplingOptions(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)),
            log: log);

        coordinator.ObservationCaptured += obs => emitted.Add(obs);

        return (coordinator, monitor, vetoGate, captureService, ocrService, log, emitted);
    }

    private static ForegroundObservation MakeObs(
        DateTimeOffset timestamp,
        string? process = "notepad",
        bool allowed = true,
        PrivacyVetoReason reason = PrivacyVetoReason.Allowed,
        int? pid = 1234)
    {
        return new ForegroundObservation(
            TimestampUtc: timestamp,
            ProcessName: allowed ? process : null,
            ProcessId: allowed ? pid : null,
            PrivacyStatus: new PrivacyVetoResult(allowed, reason));
    }

    // ── Lifecycle Tests ──────────────────────────────────────────────────────

    [Fact]
    public void Start_StartsCoordinator()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        using (coord)
        {
            Assert.False(coord.IsRunning);
            coord.Start();
            Assert.True(coord.IsRunning);
        }
    }

    [Fact]
    public void Start_Twice_IsIdempotent()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        using (coord)
        {
            coord.Start();
            coord.Start();
            Assert.True(coord.IsRunning);
        }
    }

    [Fact]
    public void Stop_StopsCoordinator()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        using (coord)
        {
            coord.Start();
            coord.Stop();
            Assert.False(coord.IsRunning);
        }
    }

    [Fact]
    public void Stop_Twice_IsIdempotent()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        using (coord)
        {
            coord.Start();
            coord.Stop();
            coord.Stop();
            Assert.False(coord.IsRunning);
        }
    }

    [Fact]
    public void Start_After_Stop_WorksCorrectly()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        using (coord)
        {
            coord.Start();
            coord.Stop();
            Assert.False(coord.IsRunning);
            coord.Start();
            Assert.True(coord.IsRunning);
        }
    }

    [Fact]
    public void Dispose_DisposesCoordinatorAndPreventsFutureStart()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        coord.Start();
        coord.Dispose();

        Assert.False(coord.IsRunning);

        // Subsequent start must be safely rejected
        coord.Start();
        Assert.False(coord.IsRunning);
    }

    [Fact]
    public void Dispose_Twice_IsIdempotent()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        coord.Dispose();
        coord.Dispose();
        Assert.False(coord.IsRunning);
    }

    // ── Privacy Enforcement Tests ────────────────────────────────────────────

    [Theory]
    [InlineData(PrivacyVetoReason.ConsentMissing)]
    [InlineData(PrivacyVetoReason.TrackingPaused)]
    [InlineData(PrivacyVetoReason.SessionLocked)]
    [InlineData(PrivacyVetoReason.SessionLockUnknown)]
    [InlineData(PrivacyVetoReason.ExcludedApplication)]
    [InlineData(PrivacyVetoReason.UnidentifiedWindow)]
    public async Task PrivacyVeto_OnIncomingObservation_FailsClosedImmediately(PrivacyVetoReason reason)
    {
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness();
        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;
            var vetoObs = MakeObs(t0, "notepad", allowed: false, reason: reason);

            await coord.ProcessObservationAsync(vetoObs);

            // Must NOT attempt capture or OCR
            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Equal(0, ocrService.RecognizeCount);

            // Must emit vetoed observation with no process name
            Assert.Single(emitted);
            Assert.Null(emitted[0].ProcessName);
            Assert.False(emitted[0].PrivacyStatus.IsAllowed);
            Assert.Equal(reason, emitted[0].PrivacyStatus.Reason);
            Assert.False(emitted[0].CaptureSucceeded);
            Assert.False(emitted[0].OcrSucceeded);
        }
    }

    [Fact]
    public async Task PrivacyVeto_FreshCheckImmediatelyBeforeCapture_AbortsCycle()
    {
        // Tests TOC/TOU defense: observation arrived allowed, but right before capture
        // the veto gate re-evaluates and says SessionLocked
        var (coord, _, vetoGate, captureService, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Tick 1: establish process stability
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

            // User locks PC right before Tick 2
            vetoGate.IsAllowed = false;
            vetoGate.Reason = PrivacyVetoReason.SessionLocked;

            // Tick 2: dwell is satisfied, but fresh veto gate check fails
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            // Capture and OCR must not have executed
            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Equal(0, ocrService.RecognizeCount);

            // Vetoed observation emitted
            Assert.Single(emitted);
            Assert.False(emitted[0].PrivacyStatus.IsAllowed);
            Assert.Equal(PrivacyVetoReason.SessionLocked, emitted[0].PrivacyStatus.Reason);
        }
    }

    [Fact]
    public async Task NullOrWhitespaceProcess_FailsClosed()
    {
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness();
        using (coord)
        {
            coord.Start();
            var obs = new ForegroundObservation(
                DateTimeOffset.UtcNow,
                ProcessName: "",
                ProcessId: 1234,
                PrivacyStatus: new PrivacyVetoResult(true, PrivacyVetoReason.Allowed));

            await coord.ProcessObservationAsync(obs);

            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Equal(0, ocrService.RecognizeCount);
            Assert.Single(emitted);
            Assert.Null(emitted[0].ProcessName);
        }
    }

    // ── Stability and Sampling Tests ─────────────────────────────────────────

    [Fact]
    public async Task UnstableProcess_DoesNotTriggerCapture()
    {
        // MinStabilityDuration = 100ms
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Tick 1 (t=0ms): process observed for first time
            await coord.ProcessObservationAsync(MakeObs(t0, "code"));

            // Only 50ms elapsed (< 100ms stability requirement)
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(50), "code"));

            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Empty(emitted);
        }
    }

    [Fact]
    public async Task StableProcess_TriggersCaptureAfterDwellElapsed()
    {
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Tick 1 (t=0ms): start dwell
            await coord.ProcessObservationAsync(MakeObs(t0, "code"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // Tick 2 (t=110ms): dwell >= 100ms met!
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(110), "code"));

            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Equal(1, ocrService.RecognizeCount);
            Assert.Single(emitted);
            Assert.Equal("code", emitted[0].ProcessName);
            Assert.True(emitted[0].CaptureSucceeded);
        }
    }

    [Fact]
    public async Task ProcessChange_ResetsStabilityDwell()
    {
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // "code" active at t=0ms and t=80ms
            await coord.ProcessObservationAsync(MakeObs(t0, "code"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(80), "code"));

            // Switch to "browser" at t=90ms (resets dwell)
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(90), "browser"));

            // "browser" at t=120ms: total dwell for "browser" is only 30ms (< 100ms)
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(120), "browser"));

            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Empty(emitted);

            // "browser" reaches 100ms at t=200ms
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(200), "browser"));

            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);
            Assert.Equal("browser", emitted[0].ProcessName);
        }
    }

    [Fact]
    public async Task SamplingInterval_IsEnforcedBetweenCaptures()
    {
        // Stability = 50ms, SamplingInterval = 200ms
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Tick 1 & 2: captures at t=60ms
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));
            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);

            // Tick 3 at t=150ms: only 90ms since last capture (< 200ms interval)
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(150), "notepad"));
            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);

            // Tick 4 at t=270ms: 210ms since last capture (>= 200ms interval) -> second capture!
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(270), "notepad"));
            Assert.Equal(2, captureService.TryCaptureForegroundCount);
            Assert.Equal(2, emitted.Count);
        }
    }

    [Fact]
    public async Task OutOfOrderObservation_ResetsStabilityAndIsIgnored()
    {
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

            // Next observation arrives with timestamp backwards in time
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(-5), "notepad"));

            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Empty(emitted);
        }
    }

    // ── Capture and OCR Execution Tests ──────────────────────────────────────

    [Fact]
    public async Task CaptureFailure_EmitsObservationWithCaptureSucceededFalse()
    {
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        captureService.ReturnSuccess = false;

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Equal(0, ocrService.RecognizeCount); // OCR never invoked on capture failure

            Assert.Single(emitted);
            Assert.False(emitted[0].CaptureSucceeded);
            Assert.False(emitted[0].OcrSucceeded);
            Assert.False(emitted[0].HasText);
        }
    }

    [Fact]
    public async Task OcrFailure_EmitsObservationWithOcrSucceededFalse_AndDisposesFrame()
    {
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        var testFrame = new CapturedFrame(4, 4, new byte[64]);
        captureService.FrameToReturn = testFrame;
        ocrService.ThrowException = true; // OCR blows up

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            // Frame MUST have been disposed despite OCR throwing
            Assert.True(testFrame.IsDisposed, "Frame must be disposed immediately even when OCR throws.");

            Assert.Single(emitted);
            Assert.True(emitted[0].CaptureSucceeded);
            Assert.False(emitted[0].OcrSucceeded);
            Assert.False(emitted[0].HasText);
        }
    }

    [Fact]
    public async Task EmptyOcrResult_EmitsHasTextFalse()
    {
        var (coord, _, _, _, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        ocrService.ResultToReturn = new OcrResult(string.Empty, Array.Empty<string>());

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            Assert.Single(emitted);
            Assert.True(emitted[0].CaptureSucceeded);
            Assert.True(emitted[0].OcrSucceeded);
            Assert.False(emitted[0].HasText);
        }
    }

    [Fact]
    public async Task SuccessfulOcr_EmitsHasTextTrue_WithoutExposingText()
    {
        var (coord, _, _, _, ocrService, log, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        const string sensitiveOcrText = "Confidential Banking Password 12345";
        ocrService.ResultToReturn = new OcrResult(sensitiveOcrText, new[] { sensitiveOcrText });

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "banking_app"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "banking_app"));

            Assert.Single(emitted);
            Assert.True(emitted[0].CaptureSucceeded);
            Assert.True(emitted[0].OcrSucceeded);
            Assert.True(emitted[0].HasText);

            // Verify the observation string representation NEVER exposes the raw text
            var obsString = emitted[0].ToString();
            Assert.DoesNotContain(sensitiveOcrText, obsString, StringComparison.OrdinalIgnoreCase);

            // Verify log NEVER exposes the raw text
            foreach (var line in log.Lines)
            {
                Assert.DoesNotContain(sensitiveOcrText, line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // ── Concurrency and Cancellation Tests ───────────────────────────────────

    [Fact]
    public async Task OverlappingCycles_AreSkippedByConcurrencyGate()
    {
        var (coord, _, _, captureService, ocrService, log, _) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)));

        // Inject delay in OCR to simulate long-running recognition
        ocrService.DelayMs = 100;

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Establish stability
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

            // Trigger first capture (runs async with delay)
            var task1 = coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(20), "notepad"));

            // Immediately trigger second observation while first is in-flight
            var task2 = coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(50), "notepad"));

            await Task.WhenAll(task1, task2);

            // Only ONE capture should have run because the second was dropped by the concurrency gate
            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Contains(log.Lines, l => l.Contains("previous cycle still in flight", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Stop_CancelsInFlightCaptureOperation()
    {
        var (coord, _, _, _, ocrService, _, _) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)));

        ocrService.DelayMs = 2000; // 2 seconds

        coord.Start();
        var t0 = DateTimeOffset.UtcNow;

        await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

        // Launch in-flight capture
        var activeTask = coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(20), "notepad"));

        // Wait briefly then Stop coordinator
        await Task.Delay(50);
        coord.Stop();

        // Must complete cleanly without throwing unhandled exceptions
        await activeTask;
        Assert.False(coord.IsRunning);
    }

    [Fact]
    public async Task NoCapture_OccursAfterStop()
    {
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)));

        using (coord)
        {
            coord.Start();
            coord.Stop();

            var t0 = DateTimeOffset.UtcNow;
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(50), "notepad"));

            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Empty(emitted);
        }
    }

    [Fact]
    public async Task SubscriberException_DoesNotCrashCoordinatorOrPreventCleanup()
    {
        var (coord, _, _, captureService, _, log, _) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        // Attach bad subscriber that throws
        coord.ObservationCaptured += _ => throw new InvalidOperationException("Subscriber bug");

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            // Must not throw out of ProcessObservationAsync
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Contains(log.Lines, l => l.Contains("Subscriber exception", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Coordinator_ToString_IsDiagnosticAndSafe()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        using (coord)
        {
            var str = coord.ToString();
            Assert.Contains("ActivityCaptureCoordinator", str);
            Assert.Contains("Running=False", str);
            Assert.Contains("Disposed=False", str);
        }
    }

    // ── C8.3 Step 4B.4 Remediation Tests ─────────────────────────────────────

    [Fact]
    public async Task Coordinator_PassesExpectedProcessNameAndId_ToCaptureService()
    {
        var (coord, _, _, captureService, _, _, _) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "vscode", pid: 4455));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "vscode", pid: 4455));

            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Equal("vscode", captureService.LastExpectedProcessName);
            Assert.Equal(4455, captureService.LastExpectedProcessId);
        }
    }

    [Fact]
    public async Task Dispose_WhileOcrIsSuspended_DoesNotThrowObjectDisposedException_AndEmitsNoObservation()
    {
        var tcs = new TaskCompletionSource<OcrResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        var frame = new CapturedFrame(4, 4, new byte[64]);
        captureService.FrameToReturn = frame;

        ocrService.RecognizeOverrideAsync = (_, _) => tcs.Task;

        coord.Start();
        var t0 = DateTimeOffset.UtcNow;

        await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
        var inFlightTask = coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

        // Wait until OCR is entered
        Assert.Equal(1, ocrService.RecognizeCount);
        Assert.False(inFlightTask.IsCompleted);

        // Dispose while OCR is suspended
        coord.Dispose();

        // Resume OCR after Dispose
        var resultAfterDispose = new OcrResult("delayed text");
        tcs.SetResult(resultAfterDispose);

        // Must complete without throwing ObjectDisposedException
        await inFlightTask;

        Assert.True(frame.IsDisposed);
        Assert.True(resultAfterDispose.IsDisposed);
        Assert.Empty(emitted);
    }

    [Fact]
    public async Task Stop_WhileOcrIsSuspended_CancelsAndEmitsNoObservation()
    {
        var tcs = new TaskCompletionSource<OcrResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        var frame = new CapturedFrame(4, 4, new byte[64]);
        captureService.FrameToReturn = frame;
        ocrService.RecognizeOverrideAsync = (_, _) => tcs.Task;

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            var inFlightTask = coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            Assert.Equal(1, ocrService.RecognizeCount);
            coord.Stop();

            var result = new OcrResult("late text");
            tcs.SetResult(result);

            await inFlightTask;

            Assert.True(frame.IsDisposed);
            Assert.True(result.IsDisposed);
            Assert.Empty(emitted);
        }
    }

    [Fact]
    public async Task StartAfterStop_RemainsSupported_AndCapturesNormally()
    {
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        using (coord)
        {
            coord.Start();
            Assert.True(coord.IsRunning);

            coord.Stop();
            Assert.False(coord.IsRunning);

            coord.Start();
            Assert.True(coord.IsRunning);

            var t0 = DateTimeOffset.UtcNow;
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);
        }
    }

    [Fact]
    public void StartAfterDispose_RemainsRejected()
    {
        var (coord, _, _, _, _, _, _) = CreateTestHarness();
        coord.Dispose();
        coord.Start();
        Assert.False(coord.IsRunning);
    }

    [Fact]
    public async Task LongObservationGap_ResetsStabilityDwell_AndPreventsImmediateCapture()
    {
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(
                minStabilityDuration: TimeSpan.FromMilliseconds(1500),
                samplingInterval: TimeSpan.FromSeconds(3),
                maxObservationGap: TimeSpan.FromSeconds(2.5)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // T0: initial observation
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            // T0 + 1000ms: normal tick (within gap, dwell = 1000ms < 1500ms)
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(1), "notepad"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // T0 + 15000ms: long gap (system sleep / stall) > 2.5s
            // Without max gap check, dwell would be 15s >= 1.5s and trigger immediate capture.
            // With max gap check, stability resets and does NOT capture!
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(15), "notepad"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // T0 + 16000ms: 1s after reset (< 1.5s) -> still no capture
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(16), "notepad"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // T0 + 17000ms: 2s after reset (>= 1.5s) -> now captures!
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(17), "notepad"));
            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);
        }
    }

    // ── C8.3 Step 4B.6 — Stability Synchronisation & Clock Cleanup Tests ─────

    [Fact]
    public async Task ConcurrentObservations_DoNotCorruptDwellCalculation()
    {
        // Two ProcessObservationAsync calls issued concurrently must both complete
        // without corrupting stability state: only one (or zero) captures should occur
        // because the concurrency gate is non-reentrant.
        var (coord, _, _, captureService, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Tick 1: start stability for "notepad"
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

            // Ticks 2a and 2b: both arrive at exactly dwell-qualifying time, fired concurrently.
            var t1 = t0.AddMilliseconds(60);
            var task2a = coord.ProcessObservationAsync(MakeObs(t1, "notepad"));
            var task2b = coord.ProcessObservationAsync(MakeObs(t1.AddMilliseconds(1), "notepad"));

            await Task.WhenAll(task2a, task2b);

            // The concurrency gate must prevent two simultaneous captures.
            // Exactly one capture should have occurred (the one that won the gate).
            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);
        }
    }

    [Fact]
    public async Task RapidObservations_SameProcess_CorrectDwellCalculatedFromFirstSeen()
    {
        // Even if observations arrive rapidly, dwell must be calculated from the timestamp
        // of the first observation for the current process (i.e., _stableSince), not the latest.
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Rapid ticks: 0, 10, 20, 30ms — all well below 100ms dwell requirement
            for (int i = 0; i < 4; i++)
                await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(i * 10), "notepad"));

            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Empty(emitted);

            // Now a tick at 110ms: dwell from t0 is 110ms >= 100ms → capture
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(110), "notepad"));

            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);
        }
    }

    [Fact]
    public async Task ProcessChange_UnderConcurrentObservations_ResetsStabilityCorrectly()
    {
        // Concurrent observations with a process switch must result in stability reset
        // regardless of interleave order. After the switch, neither process should
        // immediately capture because the new process's dwell starts fresh.
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Establish "notepad" at t=0 (first observation sets _stableSince)
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

            // "browser" appears at t=50ms and t=60ms (concurrent)
            var switchTask1 = coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(50), "browser"));
            var switchTask2 = coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "browser"));
            await Task.WhenAll(switchTask1, switchTask2);

            // 90ms since process change — still below dwell requirement for "browser"
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(90), "browser"));

            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Empty(emitted);
        }
    }

    [Fact]
    public async Task OutOfOrderObservation_UnderLock_ResetsStabilityAndIsIgnored()
    {
        // Out-of-order detection must work correctly even when concurrent calls could
        // race to update _lastObservationUtc. The in-order observation should win.
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Forward observation establishes baseline
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

            // Backwards observation (simulated clock skew / queuing delay)
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(-2), "notepad"));

            // State should be reset; next forward tick restarts dwell from scratch
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));
            // No capture: stability clock restarted at t0 - 2s, so dwell = 2060ms but
            // _stableProcessName was just re-set by the out-of-order reset, triggering
            // the process-change branch on the next observation.
            Assert.Equal(0, captureService.TryCaptureForegroundCount);
            Assert.Empty(emitted);
        }
    }

    [Fact]
    public async Task MaxGap_ResetUnderLock_PreventsImmediateCapture_AndCapturesAfterNewDwell()
    {
        // Gap reset must be performed inside the lock so concurrent observations
        // cannot observe partially-cleared stability state.
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(
                minStabilityDuration: TimeSpan.FromMilliseconds(1000),
                samplingInterval: TimeSpan.FromSeconds(5),
                maxObservationGap: TimeSpan.FromSeconds(2)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Normal tick at t=0
            await coord.ProcessObservationAsync(MakeObs(t0, "code"));
            // Normal tick at t=500ms (dwell 500ms < 1000ms)
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(500), "code"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // Large gap (> 2s) at t=10000ms: gap reset wipes accumulated dwell
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(10), "code"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // t=10500ms: only 500ms of new dwell after reset — still below 1000ms
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(10.5), "code"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // t=11100ms: 1100ms of new dwell — capture triggers
            await coord.ProcessObservationAsync(MakeObs(t0.AddSeconds(11.1), "code"));
            Assert.Equal(1, captureService.TryCaptureForegroundCount);
            Assert.Single(emitted);
        }
    }

    [Fact]
    public void Constructor_DoesNotAccept_ClockParameter()
    {
        // R3 verification: ActivityCaptureCoordinator no longer accepts an injected clock.
        // Verify via reflection that the constructor does not have a 'clock' parameter.
        var ctors = typeof(ActivityCaptureCoordinator).GetConstructors(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

        foreach (var ctor in ctors)
        {
            var hasClockParam = Array.Exists(
                ctor.GetParameters(),
                p => p.Name == "clock" || p.ParameterType == typeof(Func<DateTimeOffset>));

            Assert.False(hasClockParam,
                $"Constructor {ctor} still has a 'clock' parameter. The vestigial _clock injection (R3) was not removed.");
        }
    }

    [Fact]
    public void Constructor_HasNoDeadCode_ClockField_InPublicApi()
    {
        // R3 verification: no unused clock field on the coordinator type.
        var clockField = typeof(ActivityCaptureCoordinator).GetField(
            "_clock",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        Assert.Null(clockField);
    }

    [Fact]
    public async Task StabilityState_IsResetOnStop_SoSubsequentStartBeginsClean()
    {
        // After Stop(), stability state must be fully cleared under the lock.
        // A subsequent Start() + observations must restart dwell from zero.
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Establish partial dwell (40ms < 50ms)
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));

            coord.Stop();

            coord.Start();

            // After restart: even though timestamps continue from where they were,
            // stability is reset so we must re-establish a full dwell window.
            // t0+40ms: 40ms dwell from new zero — still below 50ms threshold
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(40), "notepad"));
            Assert.Equal(0, captureService.TryCaptureForegroundCount);

            // t0+100ms: now 60ms since the new Start → process registered at t0+40ms
            // so dwell = 60ms > 50ms → triggers capture
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(100), "notepad"));
            Assert.Equal(1, captureService.TryCaptureForegroundCount);
        }
    }

    [Fact]
    public async Task SamplingInterval_IsRecordedUnderLock_PreventingDoubleCapture()
    {
        // _lastCaptureUtc is now written inside _stateLock. Verify the sampling interval
        // is correctly enforced: a second observation immediately after the first capture
        // must be dropped by the sampling interval check.
        var (coord, _, _, captureService, _, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(
                minStabilityDuration: TimeSpan.FromMilliseconds(50),
                samplingInterval: TimeSpan.FromMilliseconds(300)));

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            // Tick 1: start dwell
            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            // Tick 2: 60ms — dwell met, capture fires
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));
            Assert.Equal(1, captureService.TryCaptureForegroundCount);

            // Tick 3: 160ms — only 100ms since last capture (< 300ms interval) → skipped
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(160), "notepad"));
            Assert.Equal(1, captureService.TryCaptureForegroundCount);

            // Tick 4: 370ms — 310ms since last capture (>= 300ms) → second capture
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(370), "notepad"));
            Assert.Equal(2, captureService.TryCaptureForegroundCount);
            Assert.Equal(2, emitted.Count);
        }
    }

    [Fact]
    public async Task OcrResult_IsDisposed_OnNormalCompletion()
    {
        var (coord, _, _, _, ocrService, _, emitted) = CreateTestHarness(
            new CaptureSamplingOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));

        var ocrResult = new OcrResult("hello world");
        ocrService.ResultToReturn = ocrResult;

        using (coord)
        {
            coord.Start();
            var t0 = DateTimeOffset.UtcNow;

            await coord.ProcessObservationAsync(MakeObs(t0, "notepad"));
            await coord.ProcessObservationAsync(MakeObs(t0.AddMilliseconds(60), "notepad"));

            Assert.True(ocrResult.IsDisposed);
            Assert.Single(emitted);
            Assert.True(emitted[0].HasText);
        }
    }
}
