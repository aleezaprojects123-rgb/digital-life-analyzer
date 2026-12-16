namespace Dla.Agent;

/// <summary>
/// Whether tracking (website recording and screen capture) is switched on. ON unless it was stopped with an emailed code:
/// only <see cref="Switch.TrackingSwitch"/> changes it, from a receipt the server signed.
///
/// It is NOT consent: consent is a separate, saved decision (see ConsentStore), and stopping never grants or removes it.
/// </summary>
public sealed class AgentState
{
    public bool TrackingEnabled { get; private set; } = true;

    /// <summary>Raised after the value changes.</summary>
    public event EventHandler? Changed;

    public void SetTrackingEnabled(bool enabled)
    {
        if (TrackingEnabled == enabled) return;
        TrackingEnabled = enabled;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
