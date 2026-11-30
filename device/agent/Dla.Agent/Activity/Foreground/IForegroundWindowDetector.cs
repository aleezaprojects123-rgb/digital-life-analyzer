namespace Dla.Agent.Activity.Foreground;

/// <summary>
/// Retrieves the process identity of the current foreground window without capturing window titles or retaining HWNDs.
/// </summary>
public interface IForegroundWindowDetector
{
    /// <summary>
    /// Attempts to identify the foreground window's owning process.
    /// Returns true if a foreground window was found and a process name was resolved.
    /// processName is the process image name without extension (e.g. "notepad").
    /// processId is the Win32 process ID.
    /// Never returns a window title or stores an HWND.
    /// </summary>
    bool TryGetForegroundProcess(out string? processName, out int? processId);
}
