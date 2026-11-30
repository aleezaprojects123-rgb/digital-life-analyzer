using System.Runtime.InteropServices;

namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Production Win32 GDI implementation of <see cref="IGdiCaptureAdapter"/>.
/// Uses <c>PrintWindow</c> with <c>PW_RENDERFULLCONTENT</c> (0x2) to request window content
/// via the Desktop Window Manager, which covers DWM-composited, WPF, UWP-hosted, and
/// Direct3D content — unlike plain <c>BitBlt</c> from <c>GetDC(hwnd)</c>, which only
/// captures GDI-rendered content.
///
/// <para><b>Capture limitation:</b> <c>PrintWindow</c> captures the window's bounding rectangle
/// as composited by DWM. The result may contain pixels from overlapping windows, transparent
/// regions, overlay widgets (notification badges, tooltips, IME candidates), or other
/// composited content visible in that rectangle. It does not guarantee that every pixel
/// belongs exclusively to the requested window's process. Callers must not treat the
/// captured frame as an isolated view of only that application's content.</para>
/// </summary>
internal sealed class WindowsGdiCaptureAdapter : IGdiCaptureAdapter
{
    // PrintWindow flag: request full DWM-rendered window content including layered/hardware content
    private const uint PwRenderFullContent = 0x2;

    // DIB constants
    private const int DibRgbColors = 0;

    public IntPtr GetForegroundWindow() => NativeGetForegroundWindow();

    public bool TryGetWindowProcessId(IntPtr hwnd, out int processId)
    {
        processId = 0;
        if (hwnd == IntPtr.Zero) return false;
        NativeGetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        processId = (int)pid;
        return true;
    }

    public bool TryGetWindowRect(IntPtr hwnd, out int left, out int top, out int width, out int height)
    {
        left = top = width = height = 0;
        var rect = new int[4]; // [0]=Left, [1]=Top, [2]=Right, [3]=Bottom (Win32 RECT)
        if (!NativeGetWindowRect(hwnd, rect)) return false;

        var w = rect[2] - rect[0];
        var h = rect[3] - rect[1];
        if (w <= 0 || h <= 0) return false;

        left = rect[0];
        top = rect[1];
        width = w;
        height = h;
        return true;
    }

    public bool IsIconic(IntPtr hwnd) => NativeIsIconic(hwnd);

    public bool TryCreateCompatibleContext(IntPtr hwnd, int width, int height,
        out IntPtr hdcWindow, out IntPtr hdcMem, out IntPtr hBitmap)
    {
        hdcWindow = IntPtr.Zero;
        hdcMem = IntPtr.Zero;
        hBitmap = IntPtr.Zero;

        hdcWindow = NativeGetDC(hwnd);
        if (hdcWindow == IntPtr.Zero) return false;

        hdcMem = NativeCreateCompatibleDC(hdcWindow);
        if (hdcMem == IntPtr.Zero) return false;

        hBitmap = NativeCreateCompatibleBitmap(hdcWindow, width, height);
        if (hBitmap == IntPtr.Zero) return false;

        NativeSelectObject(hdcMem, hBitmap);
        return true;
    }

    public bool PrintWindow(IntPtr hwnd, IntPtr hdcMem)
        => NativePrintWindow(hwnd, hdcMem, PwRenderFullContent);

    public bool TryGetDiBits(IntPtr hdcWindow, IntPtr hBitmap, int width, int height, byte[] buffer)
    {
        // Construct BITMAPINFOHEADER (40 bytes) directly to avoid nested struct reflection issues:
        // offset 0: biSize (40)
        // offset 4: biWidth (width)
        // offset 8: biHeight (-height, negative for top-down)
        // offset 12: biPlanes (1)
        // offset 14: biBitCount (32)
        // offset 16: biCompression (0 = BI_RGB)
        var bmi = new byte[40];
        BitConverter.TryWriteBytes(bmi.AsSpan(0, 4), 40);
        BitConverter.TryWriteBytes(bmi.AsSpan(4, 4), width);
        BitConverter.TryWriteBytes(bmi.AsSpan(8, 4), -height);
        BitConverter.TryWriteBytes(bmi.AsSpan(12, 2), (short)1);
        BitConverter.TryWriteBytes(bmi.AsSpan(14, 2), (short)32);
        BitConverter.TryWriteBytes(bmi.AsSpan(16, 4), 0);

        int lines = NativeGetDIBits(hdcWindow, hBitmap, 0, (uint)height, buffer, bmi, DibRgbColors);
        return lines > 0;
    }

    public void ReleaseContext(IntPtr hwnd, IntPtr hdcWindow, IntPtr hdcMem, IntPtr hBitmap)
    {
        if (hBitmap != IntPtr.Zero) NativeDeleteObject(hBitmap);
        if (hdcMem != IntPtr.Zero) NativeDeleteDC(hdcMem);
        if (hdcWindow != IntPtr.Zero && hwnd != IntPtr.Zero) NativeReleaseDC(hwnd, hdcWindow);
    }

    public void Dispose() { /* No persistent handles — all resources are opened and released per capture. */ }

    // -------------------------------------------------------------------------
    // P/Invoke declarations (no nested classes or structs)
    // -------------------------------------------------------------------------

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr NativeGetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint NativeGetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool NativeGetWindowRect(IntPtr hwnd, [Out] int[] rect);

    [DllImport("user32.dll", EntryPoint = "IsIconic")]
    private static extern bool NativeIsIconic(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetDC")]
    private static extern IntPtr NativeGetDC(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "ReleaseDC")]
    private static extern int NativeReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll", EntryPoint = "PrintWindow")]
    private static extern bool NativePrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("gdi32.dll", EntryPoint = "CreateCompatibleDC")]
    private static extern IntPtr NativeCreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", EntryPoint = "CreateCompatibleBitmap")]
    private static extern IntPtr NativeCreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll", EntryPoint = "SelectObject")]
    private static extern IntPtr NativeSelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll", EntryPoint = "DeleteObject")]
    private static extern bool NativeDeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", EntryPoint = "DeleteDC")]
    private static extern bool NativeDeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", EntryPoint = "GetDIBits")]
    private static extern int NativeGetDIBits(IntPtr hdc, IntPtr hbm, uint start,
        uint cLines, [Out] byte[] lpvBits, [In, Out] byte[] lpbmi, int uUsage);
}
