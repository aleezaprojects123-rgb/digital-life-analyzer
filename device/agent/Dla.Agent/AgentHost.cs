using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Privacy;
using Dla.Agent.Consent;
using Dla.Agent.Link;
using Dla.Agent.Startup;
using Dla.Agent.Tray;

namespace Dla.Agent;

/// <summary>
/// Starts the agent, but only if the consent gate says yes. Without consent it does nothing at all: it creates
/// no tray icon and starts nothing, because the tray is created only inside <see cref="TryStart"/>.
///
/// The onboarding screen decides when to call TryStart (after the user explicitly accepts). What the agent does for the browser
/// extension (the local link, the database) is started here, always inside the "consent is given" branch.
/// ForegroundMonitor is started alongside the link and disposed on Stop.
/// </summary>
public sealed class AgentHost : IDisposable
{
    private readonly IConsentGate _consent;
    private readonly Func<ITray> _createTray;
    private readonly Func<IAgentLink>? _createLink;
    private readonly Func<ForegroundMonitor>? _createForegroundMonitor;
    private readonly Func<IDisposable?>? _createActivityPipeline;
    private readonly IAgentLog? _log;
    private ITray? _tray;
    private IAgentLink? _link;
    private ForegroundMonitor? _foregroundMonitor;
    private IDisposable? _activityPipeline;
    private readonly IStartupRegistration? _startup;
    private readonly object _gate = new();   // Stop may be called from an exit signal on another thread

    /// <param name="consent">Says whether the user has explicitly accepted.</param>
    /// <param name="createTray">Creates the tray. It is called only after consent, never at startup.</param>
    /// <param name="createLink">Creates the local status link for the extension. Called only after consent, never at startup. Optional.</param>
    /// <param name="log">Status log for reporting failures. Optional.</param>
    /// <param name="startup">The one start-with-Windows entry. Set up only after consent, removed when there is no consent. Optional.</param>
    /// <param name="createForegroundMonitor">Creates the foreground window monitor. Called only after consent. Optional.</param>
    /// <param name="createActivityPipeline">Creates and starts the activity categorization pipeline. Called only after consent. Optional.</param>
    public AgentHost(
        IConsentGate consent,
        Func<ITray> createTray,
        Func<IAgentLink>? createLink = null,
        IAgentLog? log = null,
        IStartupRegistration? startup = null,
        Func<ForegroundMonitor>? createForegroundMonitor = null,
        Func<IDisposable?>? createActivityPipeline = null)
    {
        _startup = startup;
        _consent = consent;
        _createTray = createTray;
        _createLink = createLink;
        _createForegroundMonitor = createForegroundMonitor;
        _createActivityPipeline = createActivityPipeline;
        _log = log;
    }

    public bool IsRunning => _tray is not null;

    /// <summary>The tray, once started. null until the user has consented.</summary>
    public ITray? Tray => _tray;

    /// <summary>The status link, once started. null until the user has consented (or when no link was supplied).</summary>
    public IAgentLink? Link => _link;

    /// <summary>The foreground monitor, once started. null until the user has consented (or when no monitor was supplied).</summary>
    public ForegroundMonitor? ForegroundMonitor => _foregroundMonitor;

    /// <summary>The activity categorization pipeline, once started. null until consent (or when none was supplied).</summary>
    public IDisposable? ActivityPipeline => _activityPipeline;

    /// <returns>True if the agent is running. False if consent was not given, in which case nothing was created.</returns>
    public bool TryStart()
    {
        lock (_gate)
        {
            if (_tray is not null) return true;           // already running: never create a second tray
            if (!_consent.HasConsent)
            {
                _startup?.Remove();                       // no consent: nothing starts with Windows either
                return false;                             // and nothing else is done
            }

            var tray = _createTray();
            try
            {
                tray.Show();
            }
            catch
            {
                tray.Dispose();                           // do not leave a half-created icon behind
                throw;
            }
            _tray = tray;
            StartLink();
            StartForegroundMonitor();
            StartActivityPipeline();
            _startup?.Ensure();                           // consent is on record: DLA starts again at the next sign-in
            return true;
        }
    }

    /// <summary>The link is optional: if it cannot start for any reason, the tray and the agent carry on.</summary>
    private void StartLink()
    {
        if (_createLink is null) return;
        IAgentLink? link = null;
        try
        {
            link = _createLink();
            link.Start();
            _link = link;
        }
        catch (Exception)
        {
            link?.Dispose();
            _link = null;
        }
    }

    /// <summary>The foreground monitor is optional: if it cannot start, the rest of the agent carries on.</summary>
    private void StartForegroundMonitor()
    {
        if (_createForegroundMonitor is null) return;
        try
        {
            var monitor = _createForegroundMonitor();
            monitor.Start();
            _foregroundMonitor = monitor;
        }
        catch (Exception ex)
        {
            _log?.Write($"ForegroundMonitor failed to start ({ex.GetType().Name}): foreground tracking disabled.");
        }
    }

    /// <summary>The activity categorization pipeline is optional: if it cannot start, the rest of the agent carries on.</summary>
    private void StartActivityPipeline()
    {
        if (_createActivityPipeline is null) return;
        try
        {
            _activityPipeline = _createActivityPipeline();
        }
        catch (Exception ex)
        {
            _log?.Write($"ActivityPipeline failed to start ({ex.GetType().Name}): activity categorization disabled.");
        }
    }

    /// <summary>Removes the tray icon, closes the link, and disposes the activity pipeline and foreground monitor. Safe to call any number of times, from any exit path.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _activityPipeline?.Dispose();
            _activityPipeline = null;
            _foregroundMonitor?.Dispose();
            _foregroundMonitor = null;
            _link?.Dispose();
            _link = null;
            _tray?.Dispose();
            _tray = null;
        }
    }

    public void Dispose() => Stop();
}
