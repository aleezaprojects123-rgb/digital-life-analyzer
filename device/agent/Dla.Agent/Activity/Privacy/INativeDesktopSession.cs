namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Abstraction for querying the active input desktop object from the operating system.
/// Allows deterministic mocking of locked, access-denied, winlogon, and default desktops in tests.
/// </summary>
public interface INativeDesktopSession : IDisposable
{
    /// <summary>
    /// Attempts to open the current input desktop and retrieve its name.
    /// Safely releases any opened desktop handles before returning.
    /// </summary>
    /// <param name="desktopName">The name of the desktop (e.g. "Default", "Winlogon"), or null if inaccessible.</param>
    /// <param name="win32Error">The Win32 error code (e.g. 0 on success, 5 for ERROR_ACCESS_DENIED).</param>
    /// <returns>True if the desktop was opened and its name retrieved; false otherwise.</returns>
    bool TryGetInputDesktopName(out string? desktopName, out int win32Error);
}
