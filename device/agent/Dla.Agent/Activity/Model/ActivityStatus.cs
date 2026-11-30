namespace Dla.Agent.Activity.Model;

/// <summary>
/// Lifecycle status of an activity period (Contract 4).
/// </summary>
public enum ActivityStatus
{
    Classified,
    Reused,
    Inferred,
    Uncertain,
    Excluded
}

public static class ActivityStatusExtensions
{
    public const string Classified = "classified";
    public const string Reused = "reused";
    public const string Inferred = "inferred";
    public const string Uncertain = "uncertain";
    public const string Excluded = "excluded";

    public static string ToContractString(this ActivityStatus status) => status switch
    {
        ActivityStatus.Classified => Classified,
        ActivityStatus.Reused => Reused,
        ActivityStatus.Inferred => Inferred,
        ActivityStatus.Uncertain => Uncertain,
        ActivityStatus.Excluded => Excluded,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown activity status")
    };

    public static bool TryParseContract(string? value, out ActivityStatus status)
    {
        switch (value)
        {
            case Classified:
                status = ActivityStatus.Classified;
                return true;
            case Reused:
                status = ActivityStatus.Reused;
                return true;
            case Inferred:
                status = ActivityStatus.Inferred;
                return true;
            case Uncertain:
                status = ActivityStatus.Uncertain;
                return true;
            case Excluded:
                status = ActivityStatus.Excluded;
                return true;
            default:
                status = ActivityStatus.Uncertain;
                return false;
        }
    }
}
