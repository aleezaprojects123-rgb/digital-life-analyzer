namespace Dla.Agent.Dashboard;

/// <summary>Why the tray's "Open dashboard" item can or can not be used right now.</summary>
public enum DashboardAvailability
{
    /// <summary>The link is up and the dashboard files are there: the item can open the dashboard.</summary>
    Ready,

    /// <summary>The link is up, but the "ui" folder next to the program (or its index.html) is not there.</summary>
    FilesMissing,

    /// <summary>The agent's link is not listening (for example another program holds the port), so there is nothing to open.</summary>
    LinkNotRunning,
}

/// <summary>
/// What the tray needs from the dashboard. It exists so the tray can be tested without a real link, real files or a real
/// browser. An implementation never throws.
/// </summary>
public interface IDashboard
{
    /// <summary>Can the dashboard be opened right now? Looked at again each time, so the answer follows the files and the link.</summary>
    DashboardAvailability Check();

    /// <summary>Asks the default browser to open the dashboard, only if <see cref="Check"/> says Ready. Returns whether it was asked.</summary>
    bool Open();
}
