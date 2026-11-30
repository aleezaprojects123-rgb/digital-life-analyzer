using Dla.Agent.Consent;

namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Evaluates all privacy constraints with fresh state verification on every call.
/// Evaluation order:
///   1. Consent (IConsentGate.HasConsent)
///   2. Tracking enabled (AgentState.TrackingEnabled)
///   3. Fresh session-lock verification (ISessionLockMonitor.VerifyState — never cached)
///   4. Process name valid (non-null, non-empty)
///   5. Application not excluded (IExcludedAppPolicy.IsExcluded)
///   6. Disposal check (ShuttingDown)
///
/// Any ambiguity or null fails closed. No window titles, screenshots, or input monitoring are used.
/// </summary>
public sealed class PrivacyVetoGate : IPrivacyVetoGate
{
    private readonly IConsentGate _consent;
    private readonly AgentState _agentState;
    private readonly ISessionLockMonitor _lockMonitor;
    private readonly IExcludedAppPolicy _exclusions;
    private readonly object _gate = new();
    private bool _disposed;

    public PrivacyVetoGate(
        IConsentGate consent,
        AgentState agentState,
        ISessionLockMonitor lockMonitor,
        IExcludedAppPolicy exclusions)
    {
        _consent = consent;
        _agentState = agentState;
        _lockMonitor = lockMonitor;
        _exclusions = exclusions;
    }

    /// <inheritdoc/>
    public PrivacyVetoResult Evaluate(string? processName)
    {
        // 1. Consent gate
        if (!_consent.HasConsent)
            return new PrivacyVetoResult(false, PrivacyVetoReason.ConsentMissing);

        // 2. Tracking enabled
        if (!_agentState.TrackingEnabled)
            return new PrivacyVetoResult(false, PrivacyVetoReason.TrackingPaused);

        // 3. Fresh session-lock verification — never use cached State
        var lockState = _lockMonitor.VerifyState();
        if (lockState == SessionLockState.Locked)
            return new PrivacyVetoResult(false, PrivacyVetoReason.SessionLocked);
        if (lockState != SessionLockState.Unlocked)
            return new PrivacyVetoResult(false, PrivacyVetoReason.SessionLockUnknown);

        // 4. Process identity must be known
        if (string.IsNullOrWhiteSpace(processName))
            return new PrivacyVetoResult(false, PrivacyVetoReason.UnidentifiedWindow);

        // 5. Application exclusion check
        if (_exclusions.IsExcluded(processName))
            return new PrivacyVetoResult(false, PrivacyVetoReason.ExcludedApplication);

        // 6. Disposal check
        lock (_gate)
        {
            if (_disposed)
                return new PrivacyVetoResult(false, PrivacyVetoReason.ShuttingDown);
        }

        return new PrivacyVetoResult(true, PrivacyVetoReason.Allowed);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}
