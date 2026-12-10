using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Classification;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Model;
using Dla.Agent.Activity.Privacy;
using Dla.Agent.Storage;

namespace Dla.Agent.Activity.Tracking;

/// <summary>
/// Aggregates foreground window transitions and capture/OCR classification observations into
/// Contract 4 <see cref="ActivityPeriod"/> records and persists them to <see cref="IActivityPeriodStore"/>.
///
/// Privacy guarantees:
/// - Excluded applications produce <see cref="ActivityPeriod.CreateExcluded"/> records with null process and has_media=false.
/// - Session locks, paused tracking, and missing consent immediately close open periods without recording idle/locked time.
/// - Never persists or logs raw OCR text, window titles, URLs, or pixel data.
/// </summary>
public sealed class ActivityPeriodRecorder : IDisposable
{
    private const double MinPersistDurationSeconds = 0.05;

    private readonly IActivityPeriodStore _store;
    private readonly IActivityClassifier _classifier;
    private readonly Func<bool>? _hasMediaProvider;
    private readonly TimeSpan _maxGap;
    private readonly IAgentLog? _log;
    private readonly object _lock = new();

    private ForegroundMonitor? _foregroundMonitor;
    private IActivityCaptureCoordinator? _coordinator;
    private ActivePeriod? _current;
    private bool _disposed;

    private sealed class ActivePeriod
    {
        public DateTimeOffset StartUtc { get; }
        public DateTimeOffset LastSeenUtc { get; set; }
        public bool IsExcluded { get; }
        public string? AppProcess { get; }
        public bool HasMedia { get; set; }
        public ActivityClassificationResult Classification { get; set; }
        public bool HasCaptureClassification { get; set; }

        public ActivePeriod(
            DateTimeOffset startUtc,
            bool isExcluded,
            string? appProcess,
            bool hasMedia,
            ActivityClassificationResult classification)
        {
            StartUtc = startUtc;
            LastSeenUtc = startUtc;
            IsExcluded = isExcluded;
            AppProcess = appProcess;
            HasMedia = hasMedia;
            Classification = classification;
        }
    }

    public ActivityPeriodRecorder(
        IActivityPeriodStore store,
        IActivityClassifier classifier,
        Func<bool>? hasMediaProvider = null,
        TimeSpan? maxGap = null,
        IAgentLog? log = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _hasMediaProvider = hasMediaProvider;
        _maxGap = maxGap ?? TimeSpan.FromSeconds(5);
        _log = log;
    }

    /// <summary>Subscribes to foreground and capture coordinator events.</summary>
    public void Attach(ForegroundMonitor foregroundMonitor, IActivityCaptureCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(foregroundMonitor);
        ArgumentNullException.ThrowIfNull(coordinator);

        lock (_lock)
        {
            if (_disposed) return;
            if (_foregroundMonitor is not null || _coordinator is not null) return;

            _foregroundMonitor = foregroundMonitor;
            _coordinator = coordinator;
            _foregroundMonitor.ObservationReady += OnForegroundObservation;
            _coordinator.ObservationCaptured += OnCaptureObservation;
        }
    }

    /// <summary>Processes one foreground polling observation.</summary>
    public void OnForegroundObservation(ForegroundObservation obs)
    {
        if (obs is null) return;

        ActivityPeriod? toPersist = null;
        lock (_lock)
        {
            if (_disposed) return;

            if (_current is not null && obs.TimestampUtc < _current.LastSeenUtc)
            {
                return;
            }

            if (_current is not null && (obs.TimestampUtc - _current.LastSeenUtc) > _maxGap)
            {
                toPersist = CloseCurrentUnderLock(_current.LastSeenUtc);
            }

            if (!obs.PrivacyStatus.IsAllowed)
            {
                if (obs.PrivacyStatus.Reason == PrivacyVetoReason.ExcludedApplication)
                {
                    if (_current is { IsExcluded: true })
                    {
                        _current.LastSeenUtc = obs.TimestampUtc;
                    }
                    else
                    {
                        toPersist ??= CloseCurrentUnderLock(obs.TimestampUtc);
                        _current = new ActivePeriod(
                            obs.TimestampUtc,
                            isExcluded: true,
                            appProcess: null,
                            hasMedia: false,
                            new ActivityClassificationResult(
                                ActivityCategory.OtherUnknown,
                                EvidenceState.Missing,
                                ActivityStatus.Excluded,
                                ActivityMethod.Rules));
                    }
                }
                else
                {
                    // Locked, paused, missing consent, or unidentified window: end active period cleanly.
                    toPersist ??= CloseCurrentUnderLock(obs.TimestampUtc);
                }
            }
            else
            {
                var sanitized = ActivityClassifier.SanitizeProcessName(obs.ProcessName);
                if (sanitized is null)
                {
                    toPersist ??= CloseCurrentUnderLock(obs.TimestampUtc);
                }
                else if (_current is { IsExcluded: false } &&
                         string.Equals(_current.AppProcess, sanitized, StringComparison.OrdinalIgnoreCase))
                {
                    _current.LastSeenUtc = obs.TimestampUtc;
                }
                else
                {
                    toPersist ??= CloseCurrentUnderLock(obs.TimestampUtc);
                    var hasMedia = _hasMediaProvider?.Invoke() ?? false;
                    var initial = _classifier.Classify(sanitized, ocrResult: null, hasMedia);
                    _current = new ActivePeriod(obs.TimestampUtc, isExcluded: false, sanitized, hasMedia, initial);
                }
            }
        }

        PersistIfValid(toPersist);
    }

    /// <summary>Processes one capture + classification observation from the coordinator.</summary>
    public void OnCaptureObservation(ActivityCaptureObservation obs)
    {
        if (obs is null) return;

        ActivityPeriod? toPersist = null;
        lock (_lock)
        {
            if (_disposed) return;

            if (!obs.PrivacyStatus.IsAllowed)
            {
                if (obs.PrivacyStatus.Reason == PrivacyVetoReason.ExcludedApplication && _current is { IsExcluded: false })
                {
                    toPersist = CloseCurrentUnderLock(obs.TimestampUtc);
                    _current = new ActivePeriod(
                        obs.TimestampUtc,
                        isExcluded: true,
                        appProcess: null,
                        hasMedia: false,
                        new ActivityClassificationResult(
                            ActivityCategory.OtherUnknown,
                            EvidenceState.Missing,
                            ActivityStatus.Excluded,
                            ActivityMethod.Rules));
                }
                else if (obs.PrivacyStatus.Reason != PrivacyVetoReason.ExcludedApplication)
                {
                    toPersist = CloseCurrentUnderLock(obs.TimestampUtc);
                }
            }
            else if (obs.Classification is { } cls)
            {
                var sanitized = ActivityClassifier.SanitizeProcessName(obs.ProcessName);
                if (sanitized is not null &&
                    _current is { IsExcluded: false } &&
                    string.Equals(_current.AppProcess, sanitized, StringComparison.OrdinalIgnoreCase))
                {
                    if (obs.TimestampUtc > _current.LastSeenUtc)
                    {
                        _current.LastSeenUtc = obs.TimestampUtc;
                    }

                    if (!_current.HasCaptureClassification)
                    {
                        _current.Classification = cls;
                        _current.HasMedia = obs.HasMedia;
                        _current.HasCaptureClassification = true;
                    }
                    else if (_current.Classification.Category != cls.Category)
                    {
                        // Category genuinely shifted within the same app (e.g. browser tab change): split period.
                        toPersist = CloseCurrentUnderLock(obs.TimestampUtc);
                        _current = new ActivePeriod(obs.TimestampUtc, isExcluded: false, sanitized, obs.HasMedia, cls)
                        {
                            HasCaptureClassification = true
                        };
                    }
                    else
                    {
                        _current.HasMedia = _current.HasMedia || obs.HasMedia;
                        if (ShouldUpgrade(_current.Classification, cls))
                        {
                            _current.Classification = cls;
                        }
                    }
                }
            }
        }

        PersistIfValid(toPersist);
    }

    /// <summary>Closes and persists any currently active period.</summary>
    public void Flush(DateTimeOffset? endUtc = null)
    {
        ActivityPeriod? toPersist;
        lock (_lock)
        {
            if (_current is null) return;
            var end = endUtc.HasValue && endUtc.Value >= _current.LastSeenUtc
                ? endUtc.Value
                : _current.LastSeenUtc;
            if ((end - _current.LastSeenUtc) > _maxGap)
            {
                end = _current.LastSeenUtc;
            }
            toPersist = CloseCurrentUnderLock(end);
        }

        PersistIfValid(toPersist);
    }

    private ActivityPeriod? CloseCurrentUnderLock(DateTimeOffset endUtc)
    {
        var active = _current;
        _current = null;
        if (active is null) return null;

        var clampedEnd = endUtc >= active.StartUtc ? endUtc : active.LastSeenUtc;
        var duration = (clampedEnd - active.StartUtc).TotalSeconds;
        if (duration < MinPersistDurationSeconds) return null;

        var id = $"act-{Guid.NewGuid():D}";
        if (active.IsExcluded)
        {
            return ActivityPeriod.CreateExcluded(id, active.StartUtc, clampedEnd);
        }

        return new ActivityPeriod(
            id: id,
            start: active.StartUtc,
            end: clampedEnd,
            durationSeconds: duration,
            category: active.Classification.Category,
            evidenceState: active.Classification.EvidenceState,
            status: active.Classification.Status,
            method: active.Classification.Method,
            signals: new ActivitySignals(active.AppProcess, active.HasMedia));
    }

    private void PersistIfValid(ActivityPeriod? period)
    {
        if (period is null) return;
        try
        {
            _store.AppendActivityPeriods([period]);
        }
        catch (Exception ex)
        {
            _log?.Write($"Activity period could not be saved ({ex.GetType().Name}).");
        }
    }

    private static bool ShouldUpgrade(ActivityClassificationResult current, ActivityClassificationResult candidate)
    {
        if (candidate.EvidenceState == EvidenceState.Strong && current.EvidenceState != EvidenceState.Strong)
            return true;
        if (candidate.Status == ActivityStatus.Classified && current.Status != ActivityStatus.Classified)
            return true;
        return false;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (_foregroundMonitor is not null)
            {
                _foregroundMonitor.ObservationReady -= OnForegroundObservation;
                _foregroundMonitor = null;
            }
            if (_coordinator is not null)
            {
                _coordinator.ObservationCaptured -= OnCaptureObservation;
                _coordinator = null;
            }
        }

        Flush();

        lock (_lock)
        {
            _disposed = true;
        }
    }
}
