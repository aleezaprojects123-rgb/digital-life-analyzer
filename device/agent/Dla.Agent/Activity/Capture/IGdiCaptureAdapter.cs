namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Internal adapter that isolates Win32 GDI/User32 P/Invoke calls used for screen capture.
/// Exists solely to allow deterministic unit testing of safety checks, cleanup paths,
/// and failure handling without requiring real GDI resources or an actual screen.
/// </summary>
internal interface IGdiCaptureAdapter : IDisposable
{
    /// <summary>
    /// Returns the handle of the current foreground window, or <see cref="IntPtr.Zero"/> if none.
    /// Wraps <c>GetForegroundWindow</c>.
    /// </summary>
    IntPtr GetForegroundWindow();

    /// <summary>
    /// Retrieves the process ID owning the specified window handle.
    /// Returns false if the window handle is invalid or the PID cannot be resolved.
    /// Wraps <c>GetWindowThreadProcessId</c>.
    /// </summary>
    bool TryGetWindowProcessId(IntPtr hwnd, out int processId);

    /// <summary>
    /// Retrieves the bounding rectangle of the specified window in screen coordinates.
    /// Returns false if the window handle is invalid.
    /// Wraps <c>GetWindowRect</c>.
    /// </summary>
    bool TryGetWindowRect(IntPtr hwnd, out int left, out int top, out int width, out int height);

    /// <summary>
    /// Returns true when the window is currently minimized (iconic).
    /// Wraps <c>IsIconic</c>.
    /// </summary>
    bool IsIconic(IntPtr hwnd);

    /// <summary>
    /// Creates a compatible memory device context for the given window's device context.
    /// Returns <see cref="IntPtr.Zero"/> on failure.
    /// Wraps <c>GetDC</c> + <c>CreateCompatibleDC</c>.
    /// </summary>
    bool TryCreateCompatibleContext(IntPtr hwnd, int width, int height,
        out IntPtr hdcWindow, out IntPtr hdcMem, out IntPtr hBitmap);

    /// <summary>
    /// Renders the window content into the memory device context using <c>PrintWindow</c>
    /// with <c>PW_RENDERFULLCONTENT</c> (flag 0x2), which covers DWM-composited,
    /// WPF, UWP-hosted, and Direct3D content via the Desktop Window Manager.
    ///
    /// <para><b>Important limitation:</b> even with <c>PW_RENDERFULLCONTENT</c>,
    /// the captured rectangle is the window bounding box and may include pixels from
    /// overlapping windows, transparent regions, tooltip overlays, notification badges,
    /// or other composited content that does not belong exclusively to the target process.
    /// This is an inherent characteristic of rectangle-based GDI capture.
    /// Do not interpret the result as an isolated screenshot of only the target application.</para>
    /// </summary>
    bool PrintWindow(IntPtr hwnd, IntPtr hdcMem);

    /// <summary>
    /// Copies pixel data from the bitmap into the supplied managed byte array (BGRA32).
    /// The array must be at least <c>width * height * 4</c> bytes.
    /// Returns false if the GDI call fails.
    /// Wraps <c>GetDIBits</c>.
    /// </summary>
    bool TryGetDiBits(IntPtr hdcWindow, IntPtr hBitmap, int width, int height, byte[] buffer);

    /// <summary>
    /// Releases all GDI handles created by <see cref="TryCreateCompatibleContext"/>.
    /// Must be called on both success and failure to prevent handle leaks.
    /// </summary>
    void ReleaseContext(IntPtr hwnd, IntPtr hdcWindow, IntPtr hdcMem, IntPtr hBitmap);
}
