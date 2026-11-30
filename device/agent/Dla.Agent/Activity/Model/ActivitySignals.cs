namespace Dla.Agent.Activity.Model;

/// <summary>
/// Sanitized contextual signals container (Contract 4).
/// Policy A: When status is 'excluded', AppProcess must be null and HasMedia must be false.
/// </summary>
public sealed record ActivitySignals(string? AppProcess, bool HasMedia)
{
    public static readonly ActivitySignals Empty = new(null, false);
}
