namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Abstraction for capturing an identified foreground window into temporary in-memory pixel data.
/// Implementations must perform all capture strictly in RAM and never write to disk, database, or network.
/// Ownership of the returned <see cref="CapturedFrame"/> transfers to the caller upon successful capture.
/// </summary>
public interface IScreenCaptureService : IDisposable
{
    /// <summary>
    /// Attempts to capture the current foreground window into a temporary in-memory frame.
    /// Returns true if capture succeeded; false if the window is minimized, hidden, unavailable, or desktop is inaccessible.
    /// The caller is responsible for disposing the returned <see cref="CapturedFrame"/>.
    /// </summary>
    /// <param name="frame">The captured in-memory frame if successful, or null on failure.</param>
    /// <param name="cancellationToken">Cancellation token to abort capture.</param>
    bool TryCaptureForegroundWindow(out CapturedFrame? frame, CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to capture the current foreground window after verifying that its process matches
    /// the expected process name and/or process ID approved by the caller.
    /// Returns false if the foreground window switched, belongs to a different PID/process, or fails privacy evaluation.
    /// </summary>
    /// <param name="expectedProcessName">The expected owning process name (e.g. "notepad"), or null to skip process name matching.</param>
    /// <param name="expectedProcessId">The expected Win32 process ID, or null to skip PID matching.</param>
    /// <param name="frame">The captured in-memory frame if successful, or null on failure.</param>
    /// <param name="cancellationToken">Cancellation token to abort capture.</param>
    bool TryCaptureForegroundWindow(string? expectedProcessName, int? expectedProcessId, out CapturedFrame? frame, CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to capture the identified window handle into a temporary in-memory frame.
    /// Returns true if capture succeeded; false if the window is minimized, hidden, unavailable, or desktop is inaccessible.
    /// The caller is responsible for disposing the returned <see cref="CapturedFrame"/>.
    /// </summary>
    /// <param name="windowHandle">The native Win32 window handle (HWND) of the target window.</param>
    /// <param name="frame">The captured in-memory frame if successful, or null on failure.</param>
    /// <param name="cancellationToken">Cancellation token to abort capture.</param>
    bool TryCaptureWindow(IntPtr windowHandle, out CapturedFrame? frame, CancellationToken cancellationToken = default);
}
