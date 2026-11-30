using System.Runtime.InteropServices;
using System.Text;

namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Production Win32 implementation of <see cref="INativeDesktopSession"/>.
/// Queries the active input desktop using OpenInputDesktop and GetUserObjectInformation.
/// </summary>
public sealed class WindowsNativeDesktopSession : INativeDesktopSession
{
    private const uint DesiredAccess = 0x0001; // DESKTOP_READOBJECTS
    private const int UoiName = 2; // UOI_NAME

    public bool TryGetInputDesktopName(out string? desktopName, out int win32Error)
    {
        desktopName = null;
        win32Error = 0;

        var hDesk = OpenInputDesktop(0, false, DesiredAccess);
        if (hDesk == IntPtr.Zero)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            var sb = new StringBuilder(256);
            if (!GetUserObjectInformation(hDesk, UoiName, sb, (uint)sb.Capacity, out _))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            desktopName = sb.ToString();
            return true;
        }
        catch (Exception)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }
        finally
        {
            CloseDesktop(hDesk);
        }
    }

    public void Dispose()
    {
        // No persistent handles kept; desktop handles are opened and closed per query.
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr hObj, int nIndex, StringBuilder pvInfo, uint nLength, out uint lpnLengthNeeded);
}
