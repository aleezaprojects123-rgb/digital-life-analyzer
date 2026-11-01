using System.Diagnostics;
using System.Globalization;

namespace Dla.Agent.Dashboard;

/// <summary>Asks Windows to show an address in the user's default browser. It exists so tests never start a browser.</summary>
public interface IBrowserLauncher
{
    void Open(string url);
}

/// <summary>
/// The ONE place in the agent that starts another program: it opens the dashboard's own address in the default browser, and only
/// when the user chose "Open dashboard" in the tray. The agent never opens a browser by itself.
///
/// It will open nothing but <c>http://127.0.0.1:{port}/</c>: no other host, no path, no query, no program name. The address is
/// handed to Windows as the file name to open, with no arguments, so nothing in it can be run as a command.
/// </summary>
public sealed class BrowserLauncher : IBrowserLauncher
{
    private const string Prefix = "http://" + Link.AgentLinkConfig.LoopbackHost + ":";

    private readonly Action<ProcessStartInfo> _start;

    public BrowserLauncher() : this(info => Process.Start(info)?.Dispose()) { }

    /// <param name="start">Only tests change this (to a recorder), so a test can never start a real program.</param>
    internal BrowserLauncher(Action<ProcessStartInfo> start) => _start = start;

    /// <summary>True only for exactly http://127.0.0.1:{port}/ with a port from 1 to 65535 written without a sign, spaces or leading zeros.</summary>
    public static bool IsDashboardAddress(string? url)
    {
        if (url is null || !url.StartsWith(Prefix, StringComparison.Ordinal) || !url.EndsWith('/')) return false;
        var digits = url.AsSpan(Prefix.Length, url.Length - Prefix.Length - 1);
        if (digits.Length is < 1 or > 5) return false;
        foreach (var c in digits) if (c is < '0' or > '9') return false;
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
               && port is >= 1 and <= 65535
               && digits[0] != '0';
    }

    /// <exception cref="ArgumentException">The address is not the dashboard's own address. Nothing is started.</exception>
    public void Open(string url)
    {
        if (!IsDashboardAddress(url)) throw new ArgumentException("Only the dashboard's own address can be opened.", nameof(url));
        _start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }
}
