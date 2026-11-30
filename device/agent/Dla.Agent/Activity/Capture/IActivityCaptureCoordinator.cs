namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Minimal interface for the future activity capture coordinator.
/// Coordinates foreground window monitoring, privacy veto evaluation, transient screen capture,
/// and local OCR execution without persisting pixel data or raw text.
/// </summary>
public interface IActivityCaptureCoordinator : IDisposable
{
    /// <summary>Whether the coordinator is currently running.</summary>
    bool IsRunning { get; }

    /// <summary>
    /// Starts the capture coordination pipeline.
    /// Subsequent calls while already running are ignored.
    /// </summary>
    void Start();

    /// <summary>
    /// Stops the capture coordination pipeline and releases any active background operations.
    /// Safe to call multiple times or when not running.
    /// </summary>
    void Stop();

    /// <summary>
    /// Raised when a capture evaluation cycle completes (whether allowed, vetoed, or skipped).
    /// Emits transient diagnostic metadata only — never pixel data, OCR text, or window titles.
    /// </summary>
    event Action<ActivityCaptureObservation>? ObservationCaptured;
}
