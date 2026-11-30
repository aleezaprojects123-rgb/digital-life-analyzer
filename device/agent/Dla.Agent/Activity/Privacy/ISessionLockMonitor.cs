namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Monitors Windows session lock state using a three-state model (Unknown, Locked, Unlocked).
/// Combines reactive session-switch notifications with synchronous desktop validation.
/// </summary>
public interface ISessionLockMonitor : IDisposable
{
    /// <summary>The current evaluated lock state.</summary>
    SessionLockState State { get; }

    /// <summary>Raised when the lock state changes.</summary>
    event Action<SessionLockState>? StateChanged;

    /// <summary>
    /// Performs an immediate, fresh verification of the active input desktop.
    /// Never relies on a stale cached Unlocked state.
    /// </summary>
    SessionLockState VerifyState();
}
