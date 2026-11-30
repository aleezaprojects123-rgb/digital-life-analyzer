namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Configuration parameters for coordinator capture sampling and window stability.
/// Decouples timing and dwell decisions from hard-coded intervals and enables deterministic unit testing.
/// </summary>
public sealed record CaptureSamplingOptions
{
    /// <summary>
    /// Minimum duration the foreground window must remain continuously stable before a capture is permitted.
    /// Prevents capturing transient switching animations or half-rendered windows.
    /// </summary>
    public TimeSpan MinStabilityDuration { get; init; }

    /// <summary>
    /// Target interval between successive captures of the same active foreground window.
    /// </summary>
    public TimeSpan SamplingInterval { get; init; }

    /// <summary>
    /// Maximum allowed gap between consecutive foreground observations before stability is reset.
    /// Prevents a long pause (e.g. system sleep or monitor stall) from falsely satisfying stability dwell.
    /// </summary>
    public TimeSpan MaxObservationGap { get; init; }

    public CaptureSamplingOptions(
        TimeSpan minStabilityDuration,
        TimeSpan samplingInterval,
        TimeSpan? maxObservationGap = null)
    {
        if (minStabilityDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minStabilityDuration), "MinStabilityDuration must be positive.");
        if (samplingInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(samplingInterval), "SamplingInterval must be positive.");

        var resolvedGap = maxObservationGap ?? TimeSpan.FromSeconds(2.5);
        if (resolvedGap <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxObservationGap), "MaxObservationGap must be positive.");

        MinStabilityDuration = minStabilityDuration;
        SamplingInterval = samplingInterval;
        MaxObservationGap = resolvedGap;
    }

    /// <summary>
    /// Default conservative sampling configuration:
    /// 1.5s stability dwell, 3.0s sampling interval, 2.5s max observation gap.
    /// </summary>
    public static CaptureSamplingOptions Default => new(
        minStabilityDuration: TimeSpan.FromMilliseconds(1500),
        samplingInterval: TimeSpan.FromSeconds(3),
        maxObservationGap: TimeSpan.FromSeconds(2.5));
}
