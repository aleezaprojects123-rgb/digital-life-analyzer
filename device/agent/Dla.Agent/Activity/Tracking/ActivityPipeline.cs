using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Classification;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Ocr;
using Dla.Agent.Activity.Privacy;
using Dla.Agent.Consent;
using Dla.Agent.Storage;

namespace Dla.Agent.Activity.Tracking;

/// <summary>
/// Owns and coordinates the live Activity Categorization pipeline once user consent is verified:
/// <see cref="SessionLockMonitor"/> -> <see cref="ExcludedAppPolicy"/> -> <see cref="PrivacyVetoGate"/> ->
/// <see cref="ForegroundMonitor"/> -> <see cref="WindowsScreenCaptureService"/> + <see cref="WindowsOcrService"/> +
/// <see cref="ActivityClassifier"/> -> <see cref="ActivityCaptureCoordinator"/> -> <see cref="ActivityPeriodRecorder"/>.
/// </summary>
public sealed class ActivityPipeline : IDisposable
{
    private readonly SessionLockMonitor _lockMonitor;
    private readonly ExcludedAppPolicy _excludedPolicy;
    private readonly PrivacyVetoGate _vetoGate;
    private readonly ForegroundMonitor _foregroundMonitor;
    private readonly WindowsScreenCaptureService _captureService;
    private readonly WindowsOcrService _ocrService;
    private readonly ActivityCaptureCoordinator _coordinator;
    private readonly ActivityPeriodRecorder _recorder;
    private readonly AgentState _agentState;
    private bool _started;
    private bool _disposed;

    public ActivityPipeline(
        IConsentGate consentGate,
        AgentState agentState,
        string dataDir,
        IActivityPeriodStore store,
        Func<bool>? hasMediaProvider = null,
        IAgentLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(consentGate);
        ArgumentNullException.ThrowIfNull(agentState);
        ArgumentNullException.ThrowIfNull(store);

        _agentState = agentState;
        _lockMonitor = new SessionLockMonitor(log: log);
        _excludedPolicy = new ExcludedAppPolicy(dataDir, log: log);
        _vetoGate = new PrivacyVetoGate(consentGate, agentState, _lockMonitor, _excludedPolicy);

        var detector = new WindowsForegroundWindowDetector();
        _foregroundMonitor = new ForegroundMonitor(detector, _vetoGate, log: log);
        _captureService = new WindowsScreenCaptureService(_vetoGate, detector, log: log);
        _ocrService = new WindowsOcrService(log: log);
        var classifier = new ActivityClassifier();

        _coordinator = new ActivityCaptureCoordinator(
            _foregroundMonitor,
            _vetoGate,
            _captureService,
            _ocrService,
            CaptureSamplingOptions.Default,
            log: log,
            classifier: classifier,
            hasMediaProvider: hasMediaProvider);

        _recorder = new ActivityPeriodRecorder(
            store,
            classifier,
            hasMediaProvider: hasMediaProvider,
            log: log);
    }

    public ForegroundMonitor ForegroundMonitor => _foregroundMonitor;
    public IActivityCaptureCoordinator Coordinator => _coordinator;
    public ActivityPeriodRecorder Recorder => _recorder;
    public IExcludedAppPolicy ExcludedAppPolicy => _excludedPolicy;

    public void Start()
    {
        if (_disposed || _started) return;
        _started = true;
        _recorder.Attach(_foregroundMonitor, _coordinator);
        _agentState.Changed += OnTrackingChanged;
        _coordinator.Start();
        _foregroundMonitor.Start();
    }

    /// <summary>Pausing ends the current period at once, instead of at the next poll.</summary>
    private void OnTrackingChanged(object? sender, EventArgs e)
    {
        if (!_agentState.TrackingEnabled) _recorder.Flush(DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _agentState.Changed -= OnTrackingChanged;

        _foregroundMonitor.Dispose();
        _coordinator.Dispose();
        _recorder.Dispose();
        _ocrService.Dispose();
        _captureService.Dispose();
        _vetoGate.Dispose();
        _lockMonitor.Dispose();
    }
}
