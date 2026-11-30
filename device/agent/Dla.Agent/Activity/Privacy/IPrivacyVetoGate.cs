namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Evaluates all privacy constraints with fresh state verification on every call.
/// Returns a <see cref="PrivacyVetoResult"/> explaining whether the observation is allowed or why it is blocked.
/// </summary>
public interface IPrivacyVetoGate : IDisposable
{
    /// <summary>
    /// Evaluates consent, tracking state, session lock state (freshly verified), process identity, and application exclusions.
    /// Thread-safe; may be called from any thread.
    /// </summary>
    PrivacyVetoResult Evaluate(string? processName);
}
