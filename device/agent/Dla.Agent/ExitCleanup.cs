using Microsoft.Win32;
using System.Windows.Forms;

namespace Dla.Agent;

/// <summary>The ways the process can end. Real ones in <see cref="SystemExitSource"/>, fakes in tests.</summary>
internal interface IExitSource : IDisposable
{
    /// <summary>Windows is logging off or shutting down.</summary>
    event Action? SessionEnding;
    /// <summary>Ctrl+C in the development terminal the program was started from (`dotnet run`).</summary>
    event Action? Interrupted;
    /// <summary>The message loop has finished (normal application exit).</summary>
    event Action? ApplicationExit;
    /// <summary>The process is about to end.</summary>
    event Action? ProcessExit;
    /// <summary>An unhandled exception, on the UI thread or any other thread. The argument may be null.</summary>
    event Action<Exception?>? Crash;
}

/// <summary>
/// Makes sure the tray icon (and the status link) are removed on every way out:
///   Windows logoff or shutdown   SessionEnding,
///   Ctrl+C under `dotnet run`    Interrupted,
///   an unhandled exception       Crash (UI thread or any other thread),
///   normal application exit      ApplicationExit,
///   process exit                 ProcessExit.
/// Each one stops the host, which is safe to call many times. The only thing no code can do is run when the process
/// is force-ended (Task Manager) or killed: Windows then leaves a ghost icon until the mouse passes over it.
/// </summary>
internal sealed class ExitCleanup : IDisposable
{
    private readonly AgentHost _host;
    private readonly IExitSource _source;
    private readonly IAgentLog? _log;

    /// <summary>Asks the message loop to end (set once the loop exists). Used when Windows is ending the session.</summary>
    public Action? RequestExit { get; set; }

    /// <summary>Ends the process when there is no message loop yet (Ctrl+C while the consent window is open). Replaced by tests.</summary>
    public Action EndProcess { get; set; } = () => Environment.Exit(0);

    public ExitCleanup(AgentHost host, IExitSource source, IAgentLog? log = null)
    {
        _host = host;
        _source = source;
        _log = log;
        source.SessionEnding += OnSessionEnding;
        source.Interrupted += OnInterrupted;
        source.ApplicationExit += Stop;
        source.ProcessExit += Stop;
        source.Crash += OnCrash;
    }

    private void OnSessionEnding()
    {
        Safely(() => RequestExit?.Invoke());
        Stop();
    }

    private void OnInterrupted()
    {
        // With a message loop: ask it to end, and the application context stops the host on its own thread.
        if (RequestExit is { } request) { Safely(request); return; }
        Stop();
        Safely(EndProcess);
    }

    private void OnCrash(Exception? error)
    {
        // Only the kind of error is logged, never its message (which could contain paths or text).
        if (_host.IsRunning) Safely(() => _log?.Write($"Agent stopping after an unhandled error ({error?.GetType().Name ?? "unknown"})."));
        Stop();
    }

    private void Stop() => Safely(_host.Stop);

    private static void Safely(Action action)
    {
        try { action(); }
        catch (Exception) { /* cleanup must never throw while the process is going down */ }
    }

    public void Dispose()
    {
        _source.SessionEnding -= OnSessionEnding;
        _source.Interrupted -= OnInterrupted;
        _source.ApplicationExit -= Stop;
        _source.ProcessExit -= Stop;
        _source.Crash -= OnCrash;
    }
}

/// <summary>The real exit signals of Windows, WinForms and .NET.</summary>
internal sealed class SystemExitSource : IExitSource
{
    private readonly bool _console;

    public event Action? SessionEnding;
    public event Action? Interrupted;
    public event Action? ApplicationExit;
    public event Action? ProcessExit;
    public event Action<Exception?>? Crash;

    public SystemExitSource()
    {
        // Must be set before any window exists: errors on the UI thread then come to ThreadException instead of a dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        SystemEvents.SessionEnding += OnSessionEnding;
        Application.ApplicationExit += OnApplicationExit;
        Application.ThreadException += OnThreadException;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        _console = DevelopmentConsole.Attach();
        if (_console) Console.CancelKeyPress += OnCancelKey;
    }

    private void OnCancelKey(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;      // end through the normal cleanup, not by being killed
        Interrupted?.Invoke();
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) => SessionEnding?.Invoke();
    private void OnApplicationExit(object? sender, EventArgs e) => ApplicationExit?.Invoke();
    private void OnProcessExit(object? sender, EventArgs e) => ProcessExit?.Invoke();
    private void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e) => Crash?.Invoke(e.ExceptionObject as Exception);

    private void OnThreadException(object? sender, ThreadExceptionEventArgs e)
    {
        Crash?.Invoke(e.Exception);   // removes the icon first
        Environment.Exit(1);          // an error on the UI thread leaves the agent in an unknown state: end it cleanly
    }

    public void Dispose()
    {
        SystemEvents.SessionEnding -= OnSessionEnding;
        Application.ApplicationExit -= OnApplicationExit;
        Application.ThreadException -= OnThreadException;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        if (_console) Console.CancelKeyPress -= OnCancelKey;
    }
}

/// <summary>
/// This is a windowed program, so it has no console and Ctrl+C would not reach it. When it was started by `dotnet run`,
/// it joins that terminal's console so a developer can end it there. Started any other way it stays apart, so that Ctrl+C
/// in an unrelated console can not end it.
/// </summary>
internal static class DevelopmentConsole
{
    public static bool Attach()
    {
        if (!AttachConsole(uint.MaxValue)) return false;       // uint.MaxValue: the parent's console, if it has one
        var ids = new uint[64];
        var count = Math.Min(GetConsoleProcessList(ids, (uint)ids.Length), (uint)ids.Length);
        for (var i = 0; i < count; i++)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)ids[i]);
                if (process.ProcessName != "dotnet") continue;
                SetConsoleCtrlHandler(IntPtr.Zero, false);     // make sure Ctrl+C is not ignored
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* it has ended */ }
        }
        FreeConsole();
        return false;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList([System.Runtime.InteropServices.Out] uint[] processList, uint count);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
}
