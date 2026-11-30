namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Monitors Windows session lock state using a strict three-state model (Unknown, Locked, Unlocked).
/// Startup state is Unknown.
/// Lock notifications transition immediately to Locked.
/// Unlock notifications transition to Unknown and require fresh desktop verification.
/// Fresh verification guarantees that stale Unlocked states never permit observation.
/// </summary>
public sealed class SessionLockMonitor : ISessionLockMonitor
{
    private const string DefaultDesktopName = "Default";
    private const string WinlogonDesktopName = "Winlogon";
    private const string ScreensaverDesktopName = "Screen-saver";
    private const int ErrorAccessDenied = 5;

    private readonly INativeDesktopSession _nativeSession;
    private readonly IAgentLog? _log;
    private readonly bool _hookSystemEvents;
    private readonly object _gate = new();
    private bool _disposed;
    private SessionLockState _state = SessionLockState.Unknown;

    public SessionLockState State
    {
        get { lock (_gate) return _state; }
        private set
        {
            SessionLockState prev;
            lock (_gate)
            {
                if (_state == value) return;
                prev = _state;
                _state = value;
            }
            StateChanged?.Invoke(value);
        }
    }

    public event Action<SessionLockState>? StateChanged;

    public SessionLockMonitor(INativeDesktopSession? nativeSession = null, bool hookSystemEvents = true, IAgentLog? log = null)
    {
        _nativeSession = nativeSession ?? new WindowsNativeDesktopSession();
        _hookSystemEvents = hookSystemEvents;
        _log = log;

        if (_hookSystemEvents)
        {
            try
            {
                Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            }
            catch (Exception ex)
            {
                _log?.Write($"Failed to attach SystemEvents.SessionSwitch ({ex.GetType().Name}).");
            }
        }

        // Startup state is strictly Unknown per specification
        _state = SessionLockState.Unknown;
    }

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
        {
            OnSessionLocked();
        }
        else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
        {
            OnSessionUnlocked();
        }
    }

    public void OnSessionLocked()
    {
        _log?.Write("Session lock detected: immediately transitioning to Locked.");
        State = SessionLockState.Locked;
    }

    public void OnSessionUnlocked()
    {
        _log?.Write("Session unlock notification received: setting Unknown and re-verifying desktop.");
        State = SessionLockState.Unknown;
        VerifyState();
    }

    /// <summary>
    /// Executes a fresh verification of the active input desktop.
    /// Only verified "Default" desktop permits Unlocked.
    /// Access denied, "Winlogon", or "Screen-saver" sets Locked.
    /// Any other desktop or error sets Unknown.
    /// </summary>
    public SessionLockState VerifyState()
    {
        lock (_gate)
        {
            if (_disposed) return SessionLockState.Unknown;

            try
            {
                if (_nativeSession.TryGetInputDesktopName(out var desktopName, out var win32Error))
                {
                    if (string.Equals(desktopName, DefaultDesktopName, StringComparison.OrdinalIgnoreCase))
                    {
                        var newState = SessionLockState.Unlocked;
                        if (_state != newState) State = newState;
                        return newState;
                    }

                    if (string.Equals(desktopName, WinlogonDesktopName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(desktopName, ScreensaverDesktopName, StringComparison.OrdinalIgnoreCase))
                    {
                        var newState = SessionLockState.Locked;
                        if (_state != newState) State = newState;
                        return newState;
                    }

                    // Any unexpected or other desktop name -> Unknown (block)
                    _log?.Write($"Unrecognized input desktop '{desktopName}': setting Unknown.");
                    if (_state != SessionLockState.Unknown) State = SessionLockState.Unknown;
                    return SessionLockState.Unknown;
                }

                // If opening input desktop failed with ERROR_ACCESS_DENIED (5), Windows is on secure/locked desktop
                if (win32Error == ErrorAccessDenied)
                {
                    var newState = SessionLockState.Locked;
                    if (_state != newState) State = newState;
                    return newState;
                }

                // Any other Win32 error (e.g. invalid station, headless RDP disconnect) -> Unknown (block)
                _log?.Write($"Failed to open input desktop (Win32 error {win32Error}): setting Unknown.");
                if (_state != SessionLockState.Unknown) State = SessionLockState.Unknown;
                return SessionLockState.Unknown;
            }
            catch (Exception ex)
            {
                _log?.Write($"Exception verifying desktop state ({ex.GetType().Name}): setting Unknown.");
                if (_state != SessionLockState.Unknown) State = SessionLockState.Unknown;
                return SessionLockState.Unknown;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_hookSystemEvents)
            {
                try
                {
                    Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
                }
                catch { }
            }
            _nativeSession.Dispose();
        }
    }
}
