namespace Dla.Agent.Activity.Model;

/// <summary>
/// Method used to classify the activity period (Contract 4).
/// Initially limited strictly to rules and manual.
/// </summary>
public enum ActivityMethod
{
    Rules,
    Manual
}

public static class ActivityMethodExtensions
{
    public const string Rules = "rules";
    public const string Manual = "manual";

    public static string ToContractString(this ActivityMethod method) => method switch
    {
        ActivityMethod.Rules => Rules,
        ActivityMethod.Manual => Manual,
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unknown activity method")
    };

    public static bool TryParseContract(string? value, out ActivityMethod method)
    {
        switch (value)
        {
            case Rules:
                method = ActivityMethod.Rules;
                return true;
            case Manual:
                method = ActivityMethod.Manual;
                return true;
            default:
                method = ActivityMethod.Rules;
                return false;
        }
    }
}
