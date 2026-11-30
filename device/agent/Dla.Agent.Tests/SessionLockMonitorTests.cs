using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for SessionLockMonitor.
/// Uses fake INativeDesktopSession to control results without touching real Windows APIs.
/// </summary>
public class SessionLockMonitorTests
{
    // ── Helpers ──────────────────────────────────────────────────────────────

    private sealed class FakeDesktopSession : INativeDesktopSession
    {
        private readonly bool _returns;
        private readonly string? _name;
        private readonly int _win32Error;

        public FakeDesktopSession(bool returns, string? name = null, int win32Error = 0)
        {
            _returns = returns;
            _name = name;
            _win32Error = win32Error;
        }

        public bool TryGetInputDesktopName(out string? desktopName, out int win32Error)
        {
            desktopName = _name;
            win32Error = _win32Error;
            return _returns;
        }

        public void Dispose() { }
    }

    private static SessionLockMonitor MakeMonitor(INativeDesktopSession session)
        => new(nativeSession: session, hookSystemEvents: false);

    // ── State at startup ─────────────────────────────────────────────────────

    [Fact]
    public void Startup_state_is_Unknown()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: false, win32Error: 5));
        Assert.Equal(SessionLockState.Unknown, mon.State);
    }

    // ── VerifyState — desktop name results ───────────────────────────────────

    [Fact]
    public void Default_desktop_name_produces_Unlocked()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Default"));
        var result = mon.VerifyState();
        Assert.Equal(SessionLockState.Unlocked, result);
        Assert.Equal(SessionLockState.Unlocked, mon.State);
    }

    [Fact]
    public void Default_desktop_name_case_insensitive_produces_Unlocked()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "DEFAULT"));
        Assert.Equal(SessionLockState.Unlocked, mon.VerifyState());
    }

    [Fact]
    public void Winlogon_desktop_produces_Locked()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Winlogon"));
        var result = mon.VerifyState();
        Assert.Equal(SessionLockState.Locked, result);
        Assert.Equal(SessionLockState.Locked, mon.State);
    }

    [Fact]
    public void Screensaver_desktop_produces_Locked()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Screen-saver"));
        Assert.Equal(SessionLockState.Locked, mon.VerifyState());
    }

    [Fact]
    public void Unknown_desktop_name_produces_Unknown()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "SomethingElse"));
        Assert.Equal(SessionLockState.Unknown, mon.VerifyState());
    }

    // ── VerifyState — Win32 error results ────────────────────────────────────

    [Fact]
    public void Access_denied_error_5_produces_Locked()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: false, win32Error: 5));
        Assert.Equal(SessionLockState.Locked, mon.VerifyState());
    }

    [Fact]
    public void Other_win32_error_produces_Unknown()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: false, win32Error: 6));
        Assert.Equal(SessionLockState.Unknown, mon.VerifyState());
    }

    // ── Session switch event handlers ─────────────────────────────────────────

    [Fact]
    public void OnSessionLocked_immediately_sets_Locked()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Default"));
        mon.VerifyState(); // start Unlocked
        mon.OnSessionLocked();
        Assert.Equal(SessionLockState.Locked, mon.State);
    }

    [Fact]
    public void OnSessionUnlocked_sets_Unknown_then_verifies()
    {
        // Desktop returns Default so verify will set Unlocked
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Default"));
        mon.OnSessionLocked(); // go Locked
        mon.OnSessionUnlocked(); // should end up Unlocked after verify
        Assert.Equal(SessionLockState.Unlocked, mon.State);
    }

    [Fact]
    public void OnSessionUnlocked_when_verify_fails_stays_Locked()
    {
        // ERROR_ACCESS_DENIED means still locked even after unlock notification
        using var mon = MakeMonitor(new FakeDesktopSession(returns: false, win32Error: 5));
        mon.OnSessionLocked();
        mon.OnSessionUnlocked();
        Assert.Equal(SessionLockState.Locked, mon.State);
    }

    // ── StateChanged event ───────────────────────────────────────────────────

    [Fact]
    public void StateChanged_fires_when_state_changes()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Default"));
        var fired = new List<SessionLockState>();
        mon.StateChanged += s => fired.Add(s);
        mon.VerifyState();
        Assert.Contains(SessionLockState.Unlocked, fired);
    }

    [Fact]
    public void StateChanged_does_not_fire_when_state_unchanged()
    {
        using var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Default"));
        mon.VerifyState();
        var fired = new List<SessionLockState>();
        mon.StateChanged += s => fired.Add(s);
        mon.VerifyState(); // already Unlocked, same value
        Assert.Empty(fired);
    }

    // ── Disposal ─────────────────────────────────────────────────────────────

    [Fact]
    public void VerifyState_after_dispose_returns_Unknown()
    {
        var mon = MakeMonitor(new FakeDesktopSession(returns: true, name: "Default"));
        mon.Dispose();
        Assert.Equal(SessionLockState.Unknown, mon.VerifyState());
    }
}
