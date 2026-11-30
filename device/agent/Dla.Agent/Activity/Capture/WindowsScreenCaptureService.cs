using System.Diagnostics;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Windows-local foreground window capture service implementing <see cref="IScreenCaptureService"/>.
/// Captures the foreground window using GDI <c>PrintWindow</c> with <c>PW_RENDERFULLCONTENT</c>
/// and returns the result as a temporary in-memory <see cref="CapturedFrame"/>.
///
/// <para><b>Fail-closed design:</b> capture fails and returns no frame if the window is
/// invalid, minimized, inaccessible, has zero or negative dimensions, if any GDI API call
/// fails, or if the service has been disposed. No exception is thrown on expected failures;
/// only unexpected exceptions are propagated.</para>
///
/// <para><b>Safety and privacy integration:</b>
/// When an <see cref="IPrivacyVetoGate"/> is provided, <see cref="TryCaptureForegroundWindow"/>
/// evaluates privacy constraints (consent, tracking enabled, session lock state, unknown desktop,
/// and application exclusions) using the verified process identity from <see cref="IForegroundWindowDetector"/>.
/// If any safety condition is not satisfied, capture fails closed immediately before any native GDI
/// resource is allocated. When not provided, the caller (e.g. <c>ActivityCaptureCoordinator</c>)
/// is responsible for verifying safety prior to capture via <see cref="ForegroundObservation.PrivacyStatus"/>.</para>
///
/// <para><b>Memory safety:</b> pixel buffers exist only in managed memory. No intermediate
/// image file, temporary file, or disk path is ever used. The returned <see cref="CapturedFrame"/>
/// zeroes its buffer on disposal. No reference to pixel data is retained by this service
/// after the frame is returned. Clearing the managed buffer does not guarantee physical
/// RAM erasure, as the .NET GC may have moved or copied the array before zeroing.</para>
///
/// <para><b>GDI capture limitation:</b> <c>PrintWindow</c> captures the window's screen
/// bounding rectangle as composited by DWM. The resulting pixels may include overlapping
/// windows, transparent or semi-transparent regions, notification overlays, tooltip popups,
/// or IME candidate windows that are visually within the bounding box but do not belong
/// to the target process. This service does not claim exclusive or isolated capture of
/// the foreground application's content.</para>
/// </summary>
public sealed class WindowsScreenCaptureService : IScreenCaptureService
{
    // Maximum dimension guard: refuse captures larger than 16384 × 16384 px (268 MP).
    // This prevents runaway allocations on exotic multi-monitor configurations.
    private const int MaxDimension = 16384;

    private readonly IGdiCaptureAdapter _gdi;
    private readonly IPrivacyVetoGate? _vetoGate;
    private readonly IForegroundWindowDetector? _detector;
    private readonly IAgentLog? _log;
    private readonly Func<int, string?> _processNameResolver;
    private volatile bool _disposed;

    /// <summary>Constructs the capture service with mandatory privacy veto evaluation.</summary>
    public WindowsScreenCaptureService(
        IPrivacyVetoGate vetoGate,
        IForegroundWindowDetector? detector = null,
        IAgentLog? log = null)
        : this(
            new WindowsGdiCaptureAdapter(),
            vetoGate ?? throw new ArgumentNullException(nameof(vetoGate)),
            detector ?? new WindowsForegroundWindowDetector(),
            log,
            ResolveProcessNameNative)
    {
    }

    /// <summary>Internal constructor that accepts an injectable GDI adapter for testing.</summary>
    internal WindowsScreenCaptureService(
        IGdiCaptureAdapter gdi,
        IPrivacyVetoGate? vetoGate = null,
        IForegroundWindowDetector? detector = null,
        IAgentLog? log = null,
        Func<int, string?>? processNameResolver = null)
    {
        _gdi = gdi ?? throw new ArgumentNullException(nameof(gdi));
        _vetoGate = vetoGate;
        _detector = detector;
        _log = log;
        _processNameResolver = processNameResolver ?? ResolveProcessNameNative;
    }

    private static string? ResolveProcessNameNative(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public bool TryCaptureForegroundWindow(out CapturedFrame? frame, CancellationToken cancellationToken = default)
        => TryCaptureForegroundWindow(expectedProcessName: null, expectedProcessId: null, out frame, cancellationToken);

    /// <inheritdoc/>
    public bool TryCaptureForegroundWindow(
        string? expectedProcessName,
        int? expectedProcessId,
        out CapturedFrame? frame,
        CancellationToken cancellationToken = default)
    {
        frame = null;
        if (_disposed) return false;
        cancellationToken.ThrowIfCancellationRequested();

        // Fail closed if mandatory privacy dependencies are missing
        if (_vetoGate == null || _detector == null)
        {
            _log?.Write("Capture skipped: missing mandatory privacy gate or detector.");
            return false;
        }

        // 1. Obtain current foreground HWND
        var hwnd = _gdi.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            _log?.Write("Capture skipped: no foreground window.");
            return false;
        }

        // 2. Obtain the process ID owning this exact HWND
        if (!_gdi.TryGetWindowProcessId(hwnd, out int actualPid) || actualPid <= 0)
        {
            _log?.Write("Capture skipped: could not determine window process ID (failing closed).");
            return false;
        }

        // 3. Resolve process name from the verified PID
        var actualProcessName = _processNameResolver(actualPid);
        if (string.IsNullOrWhiteSpace(actualProcessName))
        {
            _log?.Write($"Capture skipped: could not resolve process name for PID {actualPid} (failing closed).");
            return false;
        }

        // 4. Verify process identity against expected identity approved by coordinator
        if (expectedProcessId.HasValue && actualPid != expectedProcessId.Value)
        {
            _log?.Write($"Capture skipped: foreground PID mismatch (expected {expectedProcessId.Value}, actual {actualPid}).");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(expectedProcessName) &&
            !string.Equals(expectedProcessName, actualProcessName, StringComparison.OrdinalIgnoreCase))
        {
            _log?.Write($"Capture skipped: foreground process name mismatch (expected '{expectedProcessName}', actual '{actualProcessName}').");
            return false;
        }

        // 5. Re-evaluate privacy gate for the actual process identity
        var veto = _vetoGate.Evaluate(actualProcessName);
        if (!veto.IsAllowed)
        {
            _log?.Write($"Capture skipped: privacy veto for active window '{actualProcessName}' ({veto.Reason}).");
            return false;
        }

        // 6. Detect if foreground window changed during validation
        if (_gdi.GetForegroundWindow() != hwnd)
        {
            _log?.Write("Capture skipped: foreground window changed during validation.");
            return false;
        }

        return TryCaptureWindowInternal(hwnd, out frame, cancellationToken);
    }

    /// <inheritdoc/>
    public bool TryCaptureWindow(IntPtr windowHandle, out CapturedFrame? frame, CancellationToken cancellationToken = default)
    {
        frame = null;
        if (_disposed) return false;
        cancellationToken.ThrowIfCancellationRequested();

        // Fail closed if mandatory privacy dependencies are missing
        if (_vetoGate == null || _detector == null)
        {
            _log?.Write("Capture skipped: missing mandatory privacy gate or detector.");
            return false;
        }

        if (windowHandle == IntPtr.Zero)
        {
            _log?.Write("Capture skipped: null window handle.");
            return false;
        }

        // Explicit window privacy verification: resolve PID and process name
        if (!_gdi.TryGetWindowProcessId(windowHandle, out int actualPid) || actualPid <= 0)
        {
            _log?.Write("Explicit window capture skipped: could not determine window process ID (failing closed).");
            return false;
        }

        var actualProcessName = _processNameResolver(actualPid);
        if (string.IsNullOrWhiteSpace(actualProcessName))
        {
            _log?.Write($"Explicit window capture skipped: could not resolve process name for PID {actualPid} (failing closed).");
            return false;
        }

        var veto = _vetoGate.Evaluate(actualProcessName);
        if (!veto.IsAllowed)
        {
            _log?.Write($"Explicit window capture skipped: privacy veto for window process '{actualProcessName}' ({veto.Reason}).");
            return false;
        }

        return TryCaptureWindowInternal(windowHandle, out frame, cancellationToken);
    }

    private bool TryCaptureWindowInternal(IntPtr windowHandle, out CapturedFrame? frame, CancellationToken cancellationToken)
    {
        frame = null;
        if (_disposed) return false;
        cancellationToken.ThrowIfCancellationRequested();

        if (windowHandle == IntPtr.Zero)
        {
            _log?.Write("Capture skipped: null window handle.");
            return false;
        }

        // Reject minimized windows — they have no visual content to capture.
        if (_gdi.IsIconic(windowHandle))
        {
            _log?.Write("Capture skipped: window is minimized.");
            return false;
        }

        // Obtain window dimensions.
        if (!_gdi.TryGetWindowRect(windowHandle, out _, out _, out int width, out int height))
        {
            _log?.Write("Capture skipped: GetWindowRect failed or returned zero dimensions.");
            return false;
        }

        if (width <= 0 || height <= 0)
        {
            _log?.Write($"Capture skipped: invalid window dimensions ({width}×{height}).");
            return false;
        }

        if (width > MaxDimension || height > MaxDimension)
        {
            _log?.Write($"Capture skipped: window dimensions ({width}×{height}) exceed safety limit ({MaxDimension}).");
            return false;
        }

        return TryCaptureIntoFrame(windowHandle, width, height, out frame);
    }

    /// <summary>
    /// Allocates GDI resources, calls PrintWindow, extracts pixels, and assembles the CapturedFrame.
    /// All GDI handles are released on both success and failure paths.
    /// </summary>
    private bool TryCaptureIntoFrame(IntPtr hwnd, int width, int height, out CapturedFrame? frame)
    {
        frame = null;

        var hdcWindow = IntPtr.Zero;
        var hdcMem = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;

        try
        {
            if (!_gdi.TryCreateCompatibleContext(hwnd, width, height, out hdcWindow, out hdcMem, out hBitmap))
            {
                _log?.Write("Capture skipped: failed to create GDI compatible device context.");
                return false;
            }

            // PrintWindow requests the window to render into our memory DC.
            // PW_RENDERFULLCONTENT (0x2) is used to request DWM-composited content.
            if (!_gdi.PrintWindow(hwnd, hdcMem))
            {
                _log?.Write("Capture skipped: PrintWindow returned false.");
                return false;
            }

            // Allocate the pixel buffer (BGRA32: 4 bytes per pixel).
            int stride = width * 4;
            var buffer = new byte[(long)stride * height];

            if (!_gdi.TryGetDiBits(hdcWindow, hBitmap, width, height, buffer))
            {
                _log?.Write("Capture skipped: GetDIBits failed to extract pixel data.");
                // Buffer is new and local — zeroing it here before discarding is a best-effort
                // precaution; the GC may move or collect it at any time after this method exits.
                Array.Clear(buffer, 0, buffer.Length);
                return false;
            }

            // Transfer buffer ownership to CapturedFrame, which zeros it on disposal.
            frame = new CapturedFrame(width, height, buffer, stride);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Log only the exception type — never pixel data or window titles.
            _log?.Write($"Capture failed unexpectedly ({ex.GetType().Name}).");
            return false;
        }
        finally
        {
            // Always release GDI resources regardless of success or failure.
            _gdi.ReleaseContext(hwnd, hdcWindow, hdcMem, hBitmap);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gdi.Dispose();
        _log?.Write("WindowsScreenCaptureService: disposed.");
    }

    public override string ToString()
        => _disposed ? "WindowsScreenCaptureService [Disposed]" : "WindowsScreenCaptureService";
}
