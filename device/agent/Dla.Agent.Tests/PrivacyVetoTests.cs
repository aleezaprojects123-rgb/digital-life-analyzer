using Dla.Agent.Activity.Privacy;
using Dla.Agent.Consent;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for PrivacyVetoGate.
/// Uses fake consent gate, fake AgentState, fake ISessionLockMonitor, and fake IExcludedAppPolicy.
/// Never acquires a real Windows lock.
/// </summary>
public class PrivacyVetoTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private sealed class FakeConsent : IConsentGate
    {
        public bool HasConsent { get; set; }
    }

    private sealed class FakeLockMonitor : ISessionLockMonitor
    {
        public SessionLockState State { get; private set; } = SessionLockState.Unknown;
        public event Action<SessionLockState>? StateChanged { add { } remove { } }
        public SessionLockState VerifyResult { get; set; } = SessionLockState.Unknown;

        public SessionLockState VerifyState()
        {
            State = VerifyResult;
            return VerifyResult;
        }

        public void Dispose() { }
    }

    private sealed class FakeExclusions : IExcludedAppPolicy
    {
        private readonly HashSet<string> _excluded;
        public FakeExclusions(params string[] excluded) => _excluded = new(excluded, StringComparer.OrdinalIgnoreCase);
        public bool IsExcluded(string? processName) => string.IsNullOrWhiteSpace(processName) || _excluded.Contains(processName);
        public IReadOnlySet<string> GetExcludedProcesses() => _excluded;
        public void AddExcludedProcess(string p) => _excluded.Add(p);
        public void RemoveExcludedProcess(string p) => _excluded.Remove(p);
        public void SetExcludedProcesses(IEnumerable<string> names) { _excluded.Clear(); foreach (var n in names) _excluded.Add(n); }
    }

    private static (PrivacyVetoGate gate, FakeConsent consent, AgentState state, FakeLockMonitor monitor, FakeExclusions exclusions)
        Make(bool hasConsent = true, bool trackingEnabled = true, SessionLockState lockState = SessionLockState.Unlocked, params string[] excluded)
    {
        var consent = new FakeConsent { HasConsent = hasConsent };
        var agentState = new AgentState();
        if (!trackingEnabled) agentState.SetTrackingEnabled(false);
        var monitor = new FakeLockMonitor { VerifyResult = lockState };
        var exclusions = new FakeExclusions(excluded);
        var gate = new PrivacyVetoGate(consent, agentState, monitor, exclusions);
        return (gate, consent, agentState, monitor, exclusions);
    }

    // ── Allowed path ───────────────────────────────────────────────────────────

    [Fact]
    public void All_conditions_pass_allows_observation()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unlocked);
        var result = gate.Evaluate("notepad");
        Assert.True(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.Allowed, result.Reason);
    }

    // ── Consent blocks ─────────────────────────────────────────────────────────

    [Fact]
    public void Consent_missing_blocks()
    {
        var (gate, _, _, _, _) = Make(hasConsent: false, lockState: SessionLockState.Unlocked);
        var result = gate.Evaluate("notepad");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.ConsentMissing, result.Reason);
    }

    // ── Tracking pause blocks ──────────────────────────────────────────────────

    [Fact]
    public void Tracking_paused_blocks()
    {
        var (gate, _, _, _, _) = Make(trackingEnabled: false, lockState: SessionLockState.Unlocked);
        var result = gate.Evaluate("notepad");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.TrackingPaused, result.Reason);
    }

    // ── Lock state blocks ──────────────────────────────────────────────────────

    [Fact]
    public void Session_locked_blocks()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Locked);
        var result = gate.Evaluate("notepad");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.SessionLocked, result.Reason);
    }

    [Fact]
    public void Session_unknown_blocks()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unknown);
        var result = gate.Evaluate("notepad");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.SessionLockUnknown, result.Reason);
    }

    [Fact]
    public void VerifyState_is_called_fresh_not_cached()
    {
        // Start Unlocked, then change verify result to Locked — gate must call VerifyState() not read cached State
        var (gate, _, _, monitor, _) = Make(lockState: SessionLockState.Unlocked);
        gate.Evaluate("notepad"); // call once to settle state
        monitor.VerifyResult = SessionLockState.Locked; // change result
        var result = gate.Evaluate("notepad");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.SessionLocked, result.Reason);
    }

    // ── Process name blocks ────────────────────────────────────────────────────

    [Fact]
    public void Null_process_name_blocks()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unlocked);
        var result = gate.Evaluate(null);
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.UnidentifiedWindow, result.Reason);
    }

    [Fact]
    public void Empty_process_name_blocks()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unlocked);
        var result = gate.Evaluate(string.Empty);
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.UnidentifiedWindow, result.Reason);
    }

    [Fact]
    public void Whitespace_process_name_blocks()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unlocked);
        var result = gate.Evaluate("   ");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.UnidentifiedWindow, result.Reason);
    }

    // ── Exclusion blocks ────────────────────────────────────────────────────────

    [Fact]
    public void Excluded_application_blocks()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unlocked, excluded: ["private-app"]);
        var result = gate.Evaluate("private-app");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.ExcludedApplication, result.Reason);
    }

    [Fact]
    public void Non_excluded_application_allows()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unlocked, excluded: ["private-app"]);
        var result = gate.Evaluate("notepad");
        Assert.True(result.IsAllowed);
    }

    // ── Disposal blocks ─────────────────────────────────────────────────────────

    [Fact]
    public void Disposed_gate_blocks_with_ShuttingDown()
    {
        var (gate, _, _, _, _) = Make(lockState: SessionLockState.Unlocked);
        gate.Dispose();
        var result = gate.Evaluate("notepad");
        Assert.False(result.IsAllowed);
        Assert.Equal(PrivacyVetoReason.ShuttingDown, result.Reason);
    }
}
