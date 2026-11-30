namespace Dla.Agent.Activity.Model;

/// <summary>
/// Qualitative evidence state supporting categorization (Contract 4).
/// </summary>
public enum EvidenceState
{
    Strong,
    Moderate,
    Weak,
    Conflicting,
    Missing
}

public static class EvidenceStateExtensions
{
    public const string Strong = "strong";
    public const string Moderate = "moderate";
    public const string Weak = "weak";
    public const string Conflicting = "conflicting";
    public const string Missing = "missing";

    public static string ToContractString(this EvidenceState state) => state switch
    {
        EvidenceState.Strong => Strong,
        EvidenceState.Moderate => Moderate,
        EvidenceState.Weak => Weak,
        EvidenceState.Conflicting => Conflicting,
        EvidenceState.Missing => Missing,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown evidence state")
    };

    public static bool TryParseContract(string? value, out EvidenceState state)
    {
        switch (value)
        {
            case Strong:
                state = EvidenceState.Strong;
                return true;
            case Moderate:
                state = EvidenceState.Moderate;
                return true;
            case Weak:
                state = EvidenceState.Weak;
                return true;
            case Conflicting:
                state = EvidenceState.Conflicting;
                return true;
            case Missing:
                state = EvidenceState.Missing;
                return true;
            default:
                state = EvidenceState.Missing;
                return false;
        }
    }
}
