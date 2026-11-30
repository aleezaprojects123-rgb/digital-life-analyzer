namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Three-state model for Windows session lock verification.
/// Both Unknown and Locked must unconditionally block foreground observation and capture.
/// Only verified Unlocked on the "Default" desktop permits observation.
/// </summary>
public enum SessionLockState
{
    /// <summary>
    /// Initial startup state or state when desktop validation failed, returned an unexpected code, or threw.
    /// MUST BLOCK all observation.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Confirmed locked workstation, Winlogon desktop, or access-denied secure desktop.
    /// MUST BLOCK all observation.
    /// </summary>
    Locked = 1,

    /// <summary>
    /// Confirmed unlocked session actively running on the user's interactive "Default" desktop.
    /// </summary>
    Unlocked = 2
}
