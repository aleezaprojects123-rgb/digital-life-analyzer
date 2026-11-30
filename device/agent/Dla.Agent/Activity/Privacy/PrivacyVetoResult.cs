namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Specific diagnostic reason for why an observation is allowed or vetoed by the privacy gate.
/// </summary>
public enum PrivacyVetoReason
{
    Allowed = 0,
    ConsentMissing,
    TrackingPaused,
    SessionLocked,
    SessionLockUnknown,
    UnidentifiedWindow,
    ExcludedApplication,
    ShuttingDown
}

/// <summary>
/// Result of evaluating privacy constraints for foreground activity observation.
/// </summary>
public readonly record struct PrivacyVetoResult(
    bool IsAllowed,
    PrivacyVetoReason Reason
);
