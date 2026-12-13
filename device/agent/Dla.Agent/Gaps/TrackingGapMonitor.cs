using System.Diagnostics;
using Dla.Agent.Link;

namespace Dla.Agent.Gaps;

/// <summary>What the local link hands a heartbeat to.</summary>
public interface IHeartbeatSink
{
    /// <summary>The extension in one browser says it is there, and whether website recording is stopped.</summary>
    void Heartbeat(string browser, bool stopped);
}

/// <summary>
/// Notices when tracking is off and records it: stopped with a code, paused or quit from the tray, or the extension not
/// answering while its browser is open (disabled or removed). It only records; it never turns anything on or off.
///
/// It looks at one thing about other programs: whether Chrome or Edge has a window open, and only for a browser whose
/// extension has answered at least once. It is created only after consent, and records nothing without it.
///
/// KNOWN LIMITS. Another browser profile without the extension looks like a silent extension. A program that is ended by
/// force while the PC is then restarted leaves no record.
/// </summary>
public sealed class TrackingGapMonitor : IHeartbeatSink, IDisposable
{
    public static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(15);
    /// <summary>The extension beats every 30 seconds, so this is several missed beats.</summary>
    public static readonly TimeSpan SilentAfter = TimeSpan.FromSeconds(120);
    /// <summary>A longer pause between two ticks means the PC was asleep: nobody could have answered.</summary>
    public static readonly TimeSpan SleptAfter = TimeSpan.FromSeconds(60);

    public static readonly IReadOnlyList<string> Browsers = ["chrome", "edge"];

    private const string AliveMark = "alive";
    private const string ExitMark = "exit";
    private const string BrowsersMark = "browsers";

    private readonly TrackingGapStore _store;
    private readonly Func<bool> _hasConsent;
    private readonly AgentState _state;
    private readonly Func<string, bool> _browserOpen;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan> _uptime;
    private readonly IAgentLog? _log;
    private readonly object _gate = new();
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastBeat = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _openSince = new(StringComparer.Ordinal);
    private DateTimeOffset? _lastTick;
    private DateTimeOffset _lastPrune = DateTimeOffset.MinValue;
    private System.Threading.Timer? _timer;
    private bool _quit;
    private bool _crashed;
    private bool _disposed;

    public TrackingGapMonitor(TrackingGapStore store, Func<bool> hasConsent, AgentState state, Func<string, bool>? browserOpen = null,
        Func<DateTimeOffset>? clock = null, Func<TimeSpan>? uptime = null, IAgentLog? log = null)
    {
        _store = store;
        _hasConsent = hasConsent;
        _state = state;
        _browserOpen = browserOpen ?? HasWindow;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _uptime = uptime ?? (() => TimeSpan.FromMilliseconds(Environment.TickCount64));
        _log = log;
    }

    /// <summary>Closes what the last run left open, then watches. <paramref name="timer"/> is false in tests, which call Tick themselves.</summary>
    public void Start(bool timer = true)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var now = _clock();
            var lastAlive = _store.Time(AliveMark);
            var exit = _store.Mark(ExitMark);
            if (exit == "quit")
            {
                _store.EndAll(lastAlive ?? now, except: GapReason.AppQuit);
                _store.End(GapReason.AppQuit, "", now);
            }
            else
            {
                _store.EndAll(lastAlive ?? now);
                // Ended without a goodbye, and the PC has not been restarted since: it was closed by force or crashed.
                if (exit == "" && lastAlive is { } seen && seen > now - _uptime() && now - seen > SilentAfter && _hasConsent())
                    _store.Add(GapReason.AppStopped, "", seen, now);
            }
            _store.SetMark(ExitMark, "");
            _store.SetTime(AliveMark, now);
            foreach (var browser in (_store.Mark(BrowsersMark) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (Browsers.Contains(browser)) _known.Add(browser);
            _state.Changed += OnTrackingChanged;
            if (!_state.TrackingEnabled && _hasConsent()) _store.Begin(GapReason.Paused, "", now);
            if (timer) _timer = new System.Threading.Timer(_ => SafeTick(), null, TickEvery, TickEvery);
        }
    }

    private void OnTrackingChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || _quit) return;
            var now = _clock();
            if (!_state.TrackingEnabled)
            {
                if (_hasConsent()) _store.Begin(GapReason.Paused, "", now);
            }
            else _store.End(GapReason.Paused, "", now);
        }
    }

    public void Heartbeat(string browser, bool stopped)
    {
        lock (_gate)
        {
            if (_disposed || _quit || !Browsers.Contains(browser) || !_hasConsent()) return;
            var now = _clock();
            if (_known.Add(browser)) _store.SetMark(BrowsersMark, string.Join(',', _known));
            _lastBeat[browser] = now;
            _store.End(GapReason.ExtensionSilent, browser, now);
            if (stopped) _store.Begin(GapReason.Stopped, browser, now);
            else _store.End(GapReason.Stopped, browser, now);
        }
    }

    public void Tick()
    {
        lock (_gate)
        {
            if (_disposed || _quit) return;
            var now = _clock();
            var slept = _lastTick is { } last && now - last > SleptAfter;
            _lastTick = now;
            _store.SetTime(AliveMark, now);
            if (!_hasConsent())
            {
                _store.EndAll(now);
                return;
            }
            if (now - _lastPrune >= TimeSpan.FromHours(6))
            {
                _store.Prune(now);
                _lastPrune = now;
            }
            foreach (var browser in _known)
            {
                var beat = _lastBeat.TryGetValue(browser, out var b) ? b : (DateTimeOffset?)null;
                if (!_browserOpen(browser))
                {
                    _openSince.Remove(browser);
                    _store.End(GapReason.ExtensionSilent, browser, now);
                    if (beat is null || now - beat > SilentAfter) _store.End(GapReason.Stopped, browser, beat ?? now);
                    continue;
                }
                if (!_openSince.TryGetValue(browser, out var openSince) || slept) _openSince[browser] = openSince = now;
                var quietSince = beat is { } heard && heard > openSince ? heard : openSince;
                if (now - quietSince <= SilentAfter) continue;
                _store.End(GapReason.Stopped, browser, beat ?? quietSince);
                _store.Begin(GapReason.ExtensionSilent, browser, quietSince);
            }
        }
    }

    /// <summary>The user chose Quit in the tray: tracking is off from now until the program starts again.</summary>
    public void NoteQuit()
    {
        lock (_gate)
        {
            if (_disposed || _quit || !_hasConsent()) return;
            _quit = true;
            var now = _clock();
            _store.EndAll(now);
            _store.Begin(GapReason.AppQuit, "", now);
            _store.SetMark(ExitMark, "quit");
            _store.SetTime(AliveMark, now);
        }
    }

    /// <summary>An unhandled error is ending the program: leave no "clean exit" behind, so the next start records the time as a gap.</summary>
    public void NoteCrash()
    {
        lock (_gate)
        {
            if (_disposed || _quit) return;
            _crashed = true;
            _store.SetTime(AliveMark, _clock());
        }
    }

    private void SafeTick()
    {
        try { Tick(); }
        catch (Exception ex) { _log?.Write($"Recording a tracking gap failed ({ex.GetType().Name}); it will try again."); }
    }

    private static bool HasWindow(string browser)
    {
        var found = false;
        foreach (var process in Process.GetProcessesByName(browser == "edge" ? "msedge" : "chrome"))
        {
            using (process)
            {
                try { found |= process.MainWindowHandle != IntPtr.Zero; }
                catch (InvalidOperationException) { /* it ended while we looked */ }
            }
        }
        return found;
    }

    /// <summary>A normal end (logoff, shutdown, or after Quit). It also closes the store.</summary>
    public void Dispose()
    {
        System.Threading.Timer? timer;
        lock (_gate)
        {
            if (_disposed) return;
            timer = _timer;
            _timer = null;
            _state.Changed -= OnTrackingChanged;
            if (!_quit && !_crashed)
            {
                var now = _clock();
                _store.EndAll(now);
                _store.SetTime(AliveMark, now);
                _store.SetMark(ExitMark, "clean");
            }
            _disposed = true;
        }
        timer?.Dispose();
        _store.Dispose();
    }
}
