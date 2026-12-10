using Dla.Agent.Activity.Classification;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Ocr;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Production coordinator implementing <see cref="IActivityCaptureCoordinator"/>.
/// Connects <see cref="ForegroundMonitor"/>, <see cref="IPrivacyVetoGate"/>,
/// <see cref="IScreenCaptureService"/>, and <see cref="IOcrService"/> into an ephemeral,
/// fail-closed pipeline without persisting screenshot pixels or raw OCR text.
///
/// <para><b>Dependency ownership:</b>
/// Injected services (<see cref="ForegroundMonitor"/>, <see cref="IPrivacyVetoGate"/>,
/// <see cref="IScreenCaptureService"/>, <see cref="IOcrService"/>) are owned by the caller
/// (such as <c>AgentHost</c> or the test harness). This coordinator attaches to events and
/// uses services while running, but does not dispose them on its own disposal.</para>
///
/// <para><b>Memory safety and lifecycle:</b>
/// Captured frames are in-memory BGRA32 buffers zeroed on disposal. OCR results hold
/// managed strings nulled on disposal. Every capture cycle deterministically disposes
/// <see cref="CapturedFrame"/> immediately after OCR completes, and disposes
/// <see cref="OcrResult"/> immediately after reading boolean status.
/// Raw pixels and text strings are never retained, logged, or serialized.</para>
///
/// <para><b>Concurrency model:</b>
/// All stability state (<see cref="_stableProcessName"/>, <see cref="_stableSince"/>,
/// <see cref="_lastObservationUtc"/>, <see cref="_lastCaptureUtc"/>) is read and written
/// exclusively inside <see cref="_stateLock"/>. The concurrency gate
/// (<see cref="_concurrencyGate"/>) prevents simultaneous capture/OCR cycles. The lock is
/// released before entering any long-running operation (capture, OCR) to avoid deadlocks.</para>
/// </summary>
public sealed class ActivityCaptureCoordinator : IActivityCaptureCoordinator
{
    private readonly ForegroundMonitor _foregroundMonitor;
    private readonly IPrivacyVetoGate _vetoGate;
    private readonly IScreenCaptureService _captureService;
    private readonly IOcrService _ocrService;
    private readonly IActivityClassifier? _classifier;
    private readonly Func<bool>? _hasMediaProvider;
    private readonly CaptureSamplingOptions _options;
    private readonly IAgentLog? _log;

    private readonly SemaphoreSlim _concurrencyGate = new(1, 1);
    private readonly object _stateLock = new();

    private CancellationTokenSource? _cts;
    private volatile bool _isRunning;
    private volatile bool _disposed;
    private bool _isSemaphoreDisposed;

    // Stability and cadence state — all reads/writes must occur inside _stateLock.
    private string? _stableProcessName;
    private DateTimeOffset _stableSince = DateTimeOffset.MinValue;
    private DateTimeOffset _lastCaptureUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastObservationUtc = DateTimeOffset.MinValue;

    /// <inheritdoc/>
    public bool IsRunning => _isRunning && !_disposed;

    /// <inheritdoc/>
    public event Action<ActivityCaptureObservation>? ObservationCaptured;

    public ActivityCaptureCoordinator(
        ForegroundMonitor foregroundMonitor,
        IPrivacyVetoGate vetoGate,
        IScreenCaptureService captureService,
        IOcrService ocrService,
        CaptureSamplingOptions? options = null,
        IAgentLog? log = null,
        IActivityClassifier? classifier = null,
        Func<bool>? hasMediaProvider = null)
    {
        _foregroundMonitor = foregroundMonitor ?? throw new ArgumentNullException(nameof(foregroundMonitor));
        _vetoGate = vetoGate ?? throw new ArgumentNullException(nameof(vetoGate));
        _captureService = captureService ?? throw new ArgumentNullException(nameof(captureService));
        _ocrService = ocrService ?? throw new ArgumentNullException(nameof(ocrService));
        _options = options ?? CaptureSamplingOptions.Default;
        _log = log;
        _classifier = classifier;
        _hasMediaProvider = hasMediaProvider;
    }

    /// <inheritdoc/>
    public void Start()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                _log?.Write("Cannot start ActivityCaptureCoordinator: already disposed.");
                return;
            }

            if (_isRunning) return;

            _cts = new CancellationTokenSource();
            _foregroundMonitor.ObservationReady += OnObservationReceived;
            _isRunning = true;
            _log?.Write("ActivityCaptureCoordinator: started.");
        }
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CancellationTokenSource? ctsToCancel = null;
        lock (_stateLock)
        {
            if (!_isRunning) return;

            _isRunning = false;
            _foregroundMonitor.ObservationReady -= OnObservationReceived;
            ctsToCancel = _cts;
            _cts = null;

            // Reset all stability state under the lock so no race can observe partial state.
            ResetStabilityUnderLock();
            _lastObservationUtc = DateTimeOffset.MinValue;
            _lastCaptureUtc = DateTimeOffset.MinValue;
            _log?.Write("ActivityCaptureCoordinator: stopped.");
        }

        try
        {
            ctsToCancel?.Cancel();
        }
        catch (ObjectDisposedException) { }
        finally
        {
            ctsToCancel?.Dispose();
        }
    }

    private void OnObservationReceived(ForegroundObservation observation)
    {
        _ = ProcessObservationAsync(observation);
    }

    // Outcome codes of the synchronised stability evaluation performed under _stateLock.
    private const int DecisionDropped = 0;
    private const int DecisionEmitVetoed = 1;
    private const int DecisionSkip = 2;
    private const int DecisionCapture = 3;

    /// <summary>
    /// Evaluates all stability state transitions atomically under <see cref="_stateLock"/>.
    /// Returns the action code (Decision*) the caller must take, together with the cancellation token to use.
    /// The concurrency gate (<see cref="_concurrencyGate"/>) is acquired here when
    /// <see cref="DecisionCapture"/> is returned and must be released in a
    /// <c>finally</c> block by the caller.
    /// </summary>
    private int EvaluateAndAdvanceStabilityUnderLock(
        ForegroundObservation obs,
        out CancellationToken ct)
    {
        ct = CancellationToken.None;

        lock (_stateLock)
        {
            // Guard: stopped or disposed
            if (_disposed || !_isRunning)
                return DecisionDropped;

            // ── 1. Out-of-order and excessive observation gap detection ──────────
            if (_lastObservationUtc != DateTimeOffset.MinValue)
            {
                if (obs.TimestampUtc < _lastObservationUtc)
                {
                    _log?.Write("Observation timestamp is out of order. Resetting stability.");
                    ResetStabilityUnderLock();
                    _lastObservationUtc = obs.TimestampUtc;
                    return DecisionSkip;
                }

                var gap = obs.TimestampUtc - _lastObservationUtc;
                if (gap > _options.MaxObservationGap)
                {
                    _log?.Write($"Observation gap ({gap.TotalMilliseconds}ms) exceeded maximum " +
                                $"({_options.MaxObservationGap.TotalMilliseconds}ms). Resetting stability.");
                    ResetStabilityUnderLock();
                }
            }
            _lastObservationUtc = obs.TimestampUtc;

            // ── 2. Reject vetoed or unidentifiable observations ──────────────────
            if (!obs.PrivacyStatus.IsAllowed || string.IsNullOrWhiteSpace(obs.ProcessName))
            {
                ResetStabilityUnderLock();
                return DecisionEmitVetoed;
            }

            // ── 3. Process change detection ──────────────────────────────────────
            if (!string.Equals(_stableProcessName, obs.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                _stableProcessName = obs.ProcessName;
                _stableSince = obs.TimestampUtc;
                return DecisionSkip;
            }

            // ── 4. Dwell check ───────────────────────────────────────────────────
            var dwell = obs.TimestampUtc - _stableSince;
            if (dwell < _options.MinStabilityDuration)
                return DecisionSkip;

            // ── 5. Sampling interval check ───────────────────────────────────────
            if (_lastCaptureUtc != DateTimeOffset.MinValue &&
                (obs.TimestampUtc - _lastCaptureUtc) < _options.SamplingInterval)
                return DecisionSkip;

            // ── 6. Non-blocking concurrency gate ─────────────────────────────────
            if (_isSemaphoreDisposed) return DecisionDropped;
            if (!_concurrencyGate.Wait(0))
            {
                _log?.Write("Capture cycle skipped: previous cycle still in flight.");
                return DecisionSkip;
            }

            // Gate acquired — capture proceeds. Capture CTS snapshot under the same lock.
            if (_disposed || !_isRunning)
            {
                // Raced with Stop/Dispose between the two checks above — release and drop.
                _concurrencyGate.Release();
                return DecisionDropped;
            }

            ct = _cts?.Token ?? CancellationToken.None;
            return DecisionCapture;
        }
    }

    /// <summary>
    /// Processes a single foreground observation.
    /// Internal to enable deterministic unit testing without timer dependencies.
    /// </summary>
    internal async Task ProcessObservationAsync(ForegroundObservation? obs)
    {
        if (obs == null) return;

        var decision = EvaluateAndAdvanceStabilityUnderLock(obs, out var ct);

        switch (decision)
        {
            case DecisionDropped:
                return;

            case DecisionSkip:
                return;

            case DecisionEmitVetoed:
                EmitObservation(new ActivityCaptureObservation(
                    obs.TimestampUtc,
                    null,
                    obs.PrivacyStatus,
                    captureSucceeded: false,
                    ocrSucceeded: false,
                    hasText: false));
                return;

            case DecisionCapture:
                // Concurrency gate is now held — must release in finally.
                break;
        }

        try
        {
            ct.ThrowIfCancellationRequested();

            // 7. Fresh privacy re-evaluation immediately before capture (TOC/TOU defense)
            var freshVeto = _vetoGate.Evaluate(obs.ProcessName);
            if (!freshVeto.IsAllowed)
            {
                lock (_stateLock) { ResetStabilityUnderLock(); }
                EmitObservation(new ActivityCaptureObservation(
                    obs.TimestampUtc,
                    null,
                    freshVeto,
                    captureSucceeded: false,
                    ocrSucceeded: false,
                    hasText: false));
                return;
            }

            CapturedFrame? frame = null;
            OcrResult? ocrResult = null;
            bool captureSuccess = false;
            bool ocrSuccess = false;
            bool hasText = false;
            bool hasMedia = false;
            ActivityClassificationResult? classification = null;

            try
            {
                // 8. Capture screenshot into temporary in-memory frame with verified foreground identity
                captureSuccess = _captureService.TryCaptureForegroundWindow(
                    obs.ProcessName,
                    obs.ProcessId,
                    out frame,
                    ct);

                if (captureSuccess && frame != null)
                {
                    // 9. Run local OCR on the captured in-memory frame
                    try
                    {
                        ocrResult = await _ocrService.RecognizeAsync(frame, ct);
                        ocrSuccess = ocrResult != null;
                        hasText = ocrResult != null && !ocrResult.IsEmpty;
                    }
                    finally
                    {
                        // 10. Immediately dispose CapturedFrame: zero pixel buffer in memory
                        frame.Dispose();
                        frame = null;
                    }
                }

                // 10a. Reading the screenshot takes a moment. If tracking was paused, consent withdrawn, the PC locked or the
                // program excluded meanwhile, drop the result: it is neither classified nor recorded.
                freshVeto = _vetoGate.Evaluate(obs.ProcessName);

                // 10b. Classify in memory before OCR text is disposed
                if (freshVeto.IsAllowed && _classifier is not null)
                {
                    hasMedia = _hasMediaProvider?.Invoke() ?? false;
                    classification = _classifier.Classify(obs.ProcessName, ocrResult, hasMedia);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Log only exception type — never pixel data or user content
                _log?.Write($"Capture/OCR cycle failed unexpectedly ({ex.GetType().Name}).");
            }
            finally
            {
                // Guaranteed cleanup on any error or cancellation
                frame?.Dispose();
                ocrResult?.Dispose();
            }

            // Record capture timestamp under the lock to stay consistent with other stability fields.
            lock (_stateLock)
            {
                _lastCaptureUtc = obs.TimestampUtc;
                if (_disposed || !_isRunning) return;
            }
            ct.ThrowIfCancellationRequested();

            // 11. Emit safe diagnostic metadata
            EmitObservation(new ActivityCaptureObservation(
                obs.TimestampUtc,
                freshVeto.IsAllowed ? obs.ProcessName : null,
                freshVeto,
                captureSucceeded: captureSuccess,
                ocrSucceeded: ocrSuccess,
                hasText: hasText,
                classification: classification,
                hasMedia: hasMedia));
        }
        catch (OperationCanceledException)
        {
            // Expected during Stop() or Dispose()
        }
        catch (Exception ex)
        {
            _log?.Write($"Unhandled exception in coordinator cycle ({ex.GetType().Name}).");
        }
        finally
        {
            lock (_stateLock)
            {
                if (!_isSemaphoreDisposed)
                {
                    _concurrencyGate.Release();
                }
            }
        }
    }

    /// <summary>
    /// Resets the stability tracking fields. Must be called with <see cref="_stateLock"/> held.
    /// </summary>
    private void ResetStabilityUnderLock()
    {
        _stableProcessName = null;
        _stableSince = DateTimeOffset.MinValue;
    }

    private void EmitObservation(ActivityCaptureObservation observation)
    {
        lock (_stateLock)
        {
            if (!_isRunning || _disposed) return;
        }

        try
        {
            ObservationCaptured?.Invoke(observation);
        }
        catch (Exception ex)
        {
            _log?.Write($"Subscriber exception in ObservationCaptured ({ex.GetType().Name}).");
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();

        lock (_stateLock)
        {
            _isSemaphoreDisposed = true;
            _concurrencyGate.Dispose();
        }

        _log?.Write("ActivityCaptureCoordinator: disposed.");
    }

    public override string ToString()
        => $"ActivityCaptureCoordinator [Running={IsRunning}, Disposed={_disposed}]";
}
