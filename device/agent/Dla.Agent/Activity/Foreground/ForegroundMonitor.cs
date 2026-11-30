using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Activity.Foreground;

/// <summary>
/// Polls the foreground window on a 1500 ms interval and emits <see cref="ForegroundObservation"/> events.
/// Each observation passes through the privacy veto gate with fresh session-lock verification.
/// No observations are emitted before Start() or after Dispose().
/// Pattern follows MediaCollector: System.Threading.Timer + SemaphoreSlim, no background thread retained.
/// </summary>
public sealed class ForegroundMonitor : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(1500);

    private readonly IForegroundWindowDetector _detector;
    private readonly IPrivacyVetoGate _vetoGate;
    private readonly IAgentLog? _log;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private System.Threading.Timer? _timer;
    private volatile bool _disposed;
    private volatile bool _started;

    /// <summary>Raised on the timer thread for each polled observation (allowed or vetoed).</summary>
    public event Action<ForegroundObservation>? ObservationReady;

    public ForegroundMonitor(
        IForegroundWindowDetector detector,
        IPrivacyVetoGate vetoGate,
        IAgentLog? log = null,
        Func<DateTimeOffset>? clock = null)
    {
        _detector = detector;
        _vetoGate = vetoGate;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Starts the polling timer. Safe to call once; subsequent calls are ignored.</summary>
    public void Start()
    {
        if (_disposed || _started) return;
        _started = true;
        _timer = new System.Threading.Timer(_ => _ = PollAsync(), null, PollInterval, PollInterval);
        _log?.Write("ForegroundMonitor: polling started.");
    }

    private async Task PollAsync()
    {
        if (_disposed) return;
        if (!await _busy.WaitAsync(0)) return;   // skip tick if previous one is still running
        try
        {
            if (_disposed) return;

            _detector.TryGetForegroundProcess(out var processName, out var processId);
            var veto = _vetoGate.Evaluate(processName);
            var observation = new ForegroundObservation(
                TimestampUtc: _clock(),
                ProcessName: veto.IsAllowed ? processName : null,
                ProcessId: veto.IsAllowed ? processId : null,
                PrivacyStatus: veto);

            if (!_disposed)
                ObservationReady?.Invoke(observation);
        }
        finally
        {
            _busy.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
        _busy.Dispose();
        _log?.Write("ForegroundMonitor: disposed.");
    }
}
