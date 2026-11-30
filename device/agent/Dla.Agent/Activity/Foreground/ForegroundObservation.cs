using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Activity.Foreground;

/// <summary>
/// A single foreground window observation captured by <see cref="ForegroundMonitor"/>.
/// Contains minimal process identity only. No HWND, no window title, no screen content.
/// </summary>
public sealed record ForegroundObservation(
    DateTimeOffset TimestampUtc,
    string? ProcessName,
    int? ProcessId,
    PrivacyVetoResult PrivacyStatus
);
