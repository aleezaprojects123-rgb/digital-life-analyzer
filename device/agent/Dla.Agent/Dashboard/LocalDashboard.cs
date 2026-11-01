using Dla.Agent.Link;

namespace Dla.Agent.Dashboard;

/// <summary>
/// The dashboard as the tray sees it: it can be opened when the agent's link is listening AND the dashboard files are in the
/// "ui" folder next to the program (at least ui\index.html). Both are looked at again every time, so the tray follows reality:
/// a ui folder copied in later makes the item usable at the next menu opening, and a link that could not start (for example the
/// port is taken by another program) keeps the item off, so the browser is never sent to someone else's page.
///
/// Nothing here throws. A missing folder, an unreadable path or a browser that can not be started only gives a different answer
/// (and, for the browser, one log line that names the kind of error and nothing else).
/// </summary>
public sealed class LocalDashboard : IDashboard
{
    public const string UiFolderName = "ui";
    public const string IndexFileName = "index.html";

    private readonly Func<bool> _linkListening;
    private readonly string _uiFolder;
    private readonly int _port;
    private readonly IBrowserLauncher _launcher;
    private readonly IAgentLog? _log;

    /// <param name="linkListening">Asked each time: is the agent's link up? (The link starts after the tray exists, so it can not be given earlier.)</param>
    /// <param name="uiFolder">The folder that holds index.html. See <see cref="DefaultUiFolder"/>.</param>
    /// <param name="port">The link's port. Its address is built by <see cref="AgentLinkConfig.DashboardAddress"/>.</param>
    public LocalDashboard(Func<bool> linkListening, string uiFolder, int port, IBrowserLauncher launcher, IAgentLog? log = null)
    {
        _linkListening = linkListening;
        _uiFolder = uiFolder;
        _port = port;
        _launcher = launcher;
        _log = log;
    }

    /// <summary>The "ui" folder next to the program file.</summary>
    public static string DefaultUiFolder() => Path.Combine(AppContext.BaseDirectory, UiFolderName);

    public DashboardAvailability Check()
    {
        try
        {
            if (!_linkListening()) return DashboardAvailability.LinkNotRunning;   // nothing could be served, whatever the files are
            // an empty or relative folder would be looked for in whatever the current folder is: that is "not there", never a guess
            if (string.IsNullOrWhiteSpace(_uiFolder) || !Path.IsPathRooted(_uiFolder)) return DashboardAvailability.FilesMissing;
            return File.Exists(Path.Combine(_uiFolder, IndexFileName)) ? DashboardAvailability.Ready : DashboardAvailability.FilesMissing;
        }
        catch (Exception)
        {
            return DashboardAvailability.LinkNotRunning;
        }
    }

    public bool Open()
    {
        if (Check() != DashboardAvailability.Ready) return false;
        try
        {
            _launcher.Open(AgentLinkConfig.DashboardAddress(_port));
            return true;
        }
        catch (Exception ex)
        {
            _log?.Write($"The dashboard could not be opened in the browser ({ex.GetType().Name}).");
            return false;
        }
    }
}
