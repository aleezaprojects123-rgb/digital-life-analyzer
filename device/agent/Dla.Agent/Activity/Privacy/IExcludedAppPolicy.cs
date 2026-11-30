namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// User-controlled application exclusion policy.
/// Evaluates whether a process is privacy-excluded.
/// Unknown or invalid process identities fail closed.
/// </summary>
public interface IExcludedAppPolicy
{
    /// <summary>
    /// Checks if a process is privacy-excluded.
    /// If processName is null, empty, or whitespace, fails closed and returns true.
    /// </summary>
    bool IsExcluded(string? processName);

    /// <summary>Returns the current set of excluded process names (normalized without .exe).</summary>
    IReadOnlySet<string> GetExcludedProcesses();

    /// <summary>Adds a process name to the exclusion policy and persists the change.</summary>
    void AddExcludedProcess(string processName);

    /// <summary>Removes a process name from the exclusion policy and persists the change.</summary>
    void RemoveExcludedProcess(string processName);

    /// <summary>Replaces all excluded processes and persists the change.</summary>
    void SetExcludedProcesses(IEnumerable<string> processNames);
}
