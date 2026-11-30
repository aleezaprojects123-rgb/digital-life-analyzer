using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Dla.Agent.Activity.Foreground;

/// <summary>
/// Retrieves the foreground window process identity using Win32 P/Invoke.
/// GetForegroundWindow is ONLY permitted here (approved by DevelopmentShellTests).
/// The HWND is local-only and discarded immediately after PID resolution.
/// No window title is ever captured (GetWindowText / GetWindowTextLength are not called).
/// </summary>
public sealed class WindowsForegroundWindowDetector : IForegroundWindowDetector
{
    /// <inheritdoc/>
    public bool TryGetForegroundProcess(out string? processName, out int? processId)
    {
        processName = null;
        processId = null;

        try
        {
            // HWND is a local temporary — discarded after PID resolution, never stored or returned
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;

            processId = (int)pid;

            // Resolve name from PID; fall back gracefully for elevated processes
            try
            {
                using var process = Process.GetProcessById((int)pid);
                processName = process.ProcessName;
            }
            catch (ArgumentException)
            {
                // Process already exited
                return false;
            }
            catch (InvalidOperationException)
            {
                // Process no longer accessible
                return false;
            }
            catch (Win32Exception)
            {
                // Access denied for elevated process name — processId still valid, name unknown
                processName = null;
                return false;
            }

            return !string.IsNullOrWhiteSpace(processName);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
