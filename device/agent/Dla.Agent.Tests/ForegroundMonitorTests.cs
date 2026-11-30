using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for ForegroundMonitor.
/// Uses fake detector and veto gate. No real Windows APIs are invoked.
/// </summary>
public class ForegroundMonitorTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private sealed class FakeDetector : IForegroundWindowDetector
    {
        public string? ProcessName { get; set; }
        public int? ProcessId { get; set; }
        public bool Returns { get; set; } = true;

        public bool TryGetForegroundProcess(out string? processName, out int? processId)
        {
            processName = ProcessName;
            processId = ProcessId;
            return Returns;
        }
    }

    private sealed class FakeVetoGate : IPrivacyVetoGate
    {
        public PrivacyVetoResult Result { get; set; } = new(true, PrivacyVetoReason.Allowed);
        public PrivacyVetoResult Evaluate(string? processName) => Result;
        public void Dispose() { }
    }

    private static DateTimeOffset FixedClock() => new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static (ForegroundMonitor monitor, FakeDetector detector, FakeVetoGate gate, List<ForegroundObservation> observations)
        MakeMonitor(string? processName = "notepad", bool allowed = true, PrivacyVetoReason reason = PrivacyVetoReason.Allowed)
    {
        var detector = new FakeDetector { ProcessName = processName, ProcessId = 1234, Returns = processName != null };
        var gate = new FakeVetoGate { Result = new(allowed, reason) };
        var observations = new List<ForegroundObservation>();
        var monitor = new ForegroundMonitor(detector, gate, clock: FixedClock);
        monitor.ObservationReady += obs => { lock (observations) observations.Add(obs); };
        return (monitor, detector, gate, observations);
    }

    // ── No observation before Start ───────────────────────────────────────────

    [Fact]
    public void No_observation_emitted_before_Start()
    {
        var (monitor, _, _, observations) = MakeMonitor();
        // Do NOT call Start
        Thread.Sleep(50);
        Assert.Empty(observations);
        monitor.Dispose();
    }

    // ── No observation after Dispose ──────────────────────────────────────────

    [Fact]
    public async Task No_observation_after_Dispose()
    {
        var (monitor, _, _, observations) = MakeMonitor();
        monitor.Dispose();
        // Even if Start was never called, dispose is safe
        await Task.Delay(50);
        Assert.Empty(observations);
    }

    // ── Allowed observation includes process info ─────────────────────────────

    [Fact]
    public async Task Allowed_observation_includes_process_info()
    {
        var (monitor, _, _, observations) = MakeMonitor("notepad", allowed: true);
        monitor.Start();
        await Task.Delay(3500); // wait for at least one poll (1500ms interval)
        monitor.Dispose();

        Assert.NotEmpty(observations);
        var first = observations[0];
        Assert.True(first.PrivacyStatus.IsAllowed);
        Assert.Equal("notepad", first.ProcessName);
        Assert.Equal(1234, first.ProcessId);
    }

    // ── Vetoed observation strips process info ────────────────────────────────

    [Fact]
    public async Task Vetoed_observation_strips_process_info()
    {
        var (monitor, _, _, observations) = MakeMonitor("notepad", allowed: false, reason: PrivacyVetoReason.SessionLocked);
        monitor.Start();
        await Task.Delay(3500);
        monitor.Dispose();

        Assert.NotEmpty(observations);
        var first = observations[0];
        Assert.False(first.PrivacyStatus.IsAllowed);
        Assert.Equal(PrivacyVetoReason.SessionLocked, first.PrivacyStatus.Reason);
        Assert.Null(first.ProcessName);
        Assert.Null(first.ProcessId);
    }

    // ── Veto reasons propagated correctly ────────────────────────────────────

    [Theory]
    [InlineData(PrivacyVetoReason.ConsentMissing)]
    [InlineData(PrivacyVetoReason.TrackingPaused)]
    [InlineData(PrivacyVetoReason.SessionLocked)]
    [InlineData(PrivacyVetoReason.SessionLockUnknown)]
    [InlineData(PrivacyVetoReason.ExcludedApplication)]
    [InlineData(PrivacyVetoReason.UnidentifiedWindow)]
    public async Task Veto_reason_is_propagated_in_observation(PrivacyVetoReason reason)
    {
        var (monitor, _, _, observations) = MakeMonitor("app", allowed: false, reason: reason);
        monitor.Start();
        await Task.Delay(3500);
        monitor.Dispose();

        Assert.NotEmpty(observations);
        Assert.Equal(reason, observations[0].PrivacyStatus.Reason);
    }

    // ── Double Start is safe ──────────────────────────────────────────────────

    [Fact]
    public async Task Double_Start_is_safe()
    {
        var (monitor, _, _, _) = MakeMonitor();
        monitor.Start();
        monitor.Start(); // should not throw or create a second timer
        await Task.Delay(100);
        monitor.Dispose();
    }

    // ── Double Dispose is safe ────────────────────────────────────────────────

    [Fact]
    public void Double_Dispose_is_safe()
    {
        var (monitor, _, _, _) = MakeMonitor();
        monitor.Dispose();
        monitor.Dispose(); // should not throw
    }

    // ── Timestamp from clock ──────────────────────────────────────────────────

    [Fact]
    public async Task Timestamp_comes_from_injected_clock()
    {
        var (monitor, _, _, observations) = MakeMonitor();
        monitor.Start();
        await Task.Delay(3500);
        monitor.Dispose();

        Assert.NotEmpty(observations);
        Assert.Equal(FixedClock(), observations[0].TimestampUtc);
    }
}
