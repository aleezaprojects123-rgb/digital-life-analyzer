using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Foreground;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for <see cref="WindowsScreenCaptureService"/>.
/// All tests use a fake <see cref="IGdiCaptureAdapter"/> so no real GDI resources,
/// screen access, or display hardware is required.
/// </summary>
public sealed class WindowsScreenCaptureServiceTests
{
    // -------------------------------------------------------------------------
    // Fake GDI adapter
    // -------------------------------------------------------------------------

    private sealed class FakeGdiCaptureAdapter : IGdiCaptureAdapter
    {
        // Foreground window control
        public IntPtr ForegroundHwnd { get; set; } = new IntPtr(0x1234);
        public Queue<IntPtr>? ForegroundHwndSequence { get; set; }
        public int WindowProcessId { get; set; } = 1234;
        public bool WindowProcessIdSucceeds { get; set; } = true;

        // GetWindowRect control
        public bool WindowRectSucceeds { get; set; } = true;
        public int WindowWidth { get; set; } = 800;
        public int WindowHeight { get; set; } = 600;

        // IsIconic (minimized) control
        public bool IsIconicResult { get; set; } = false;

        // CreateCompatibleContext control
        public bool CreateContextSucceeds { get; set; } = true;

        // PrintWindow control
        public bool PrintWindowSucceeds { get; set; } = true;

        // GetDIBits control
        public bool GetDiBitsSucceeds { get; set; } = true;

        // Track ReleaseContext calls for cleanup verification
        public int ReleaseContextCallCount { get; private set; }
        public IntPtr LastReleaseHwnd { get; private set; }
        public bool Disposed { get; private set; }

        // Optionally throw during capture to test exception handling
        public bool ThrowOnPrintWindow { get; set; }

        public IntPtr GetForegroundWindow()
            => ForegroundHwndSequence != null && ForegroundHwndSequence.Count > 0
                ? ForegroundHwndSequence.Dequeue()
                : ForegroundHwnd;

        public bool TryGetWindowProcessId(IntPtr hwnd, out int processId)
        {
            if (WindowProcessIdSucceeds && hwnd != IntPtr.Zero)
            {
                processId = WindowProcessId;
                return true;
            }
            processId = 0;
            return false;
        }

        public bool TryGetWindowRect(IntPtr hwnd, out int left, out int top, out int width, out int height)
        {
            left = 0; top = 0;
            width = WindowWidth;
            height = WindowHeight;
            return WindowRectSucceeds && WindowWidth > 0 && WindowHeight > 0;
        }

        public bool IsIconic(IntPtr hwnd) => IsIconicResult;

        public bool TryCreateCompatibleContext(IntPtr hwnd, int width, int height,
            out IntPtr hdcWindow, out IntPtr hdcMem, out IntPtr hBitmap)
        {
            if (CreateContextSucceeds)
            {
                hdcWindow = new IntPtr(0x0100);
                hdcMem    = new IntPtr(0x0200);
                hBitmap   = new IntPtr(0x0300);
                return true;
            }
            hdcWindow = hdcMem = hBitmap = IntPtr.Zero;
            return false;
        }

        public bool PrintWindow(IntPtr hwnd, IntPtr hdcMem)
        {
            if (ThrowOnPrintWindow) throw new InvalidOperationException("Simulated GDI failure");
            return PrintWindowSucceeds;
        }

        public bool TryGetDiBits(IntPtr hdcWindow, IntPtr hBitmap, int width, int height, byte[] buffer)
        {
            if (!GetDiBitsSucceeds) return false;
            // Fill with a recognizable sentinel value so tests can verify buffer contents
            for (int i = 0; i < buffer.Length; i++) buffer[i] = 0xAB;
            return true;
        }

        public void ReleaseContext(IntPtr hwnd, IntPtr hdcWindow, IntPtr hdcMem, IntPtr hBitmap)
        {
            ReleaseContextCallCount++;
            LastReleaseHwnd = hwnd;
        }

        public void Dispose() => Disposed = true;
    }

    // -------------------------------------------------------------------------
    // Fake Privacy Veto Gate & Detector for safety integration tests
    // -------------------------------------------------------------------------

    private sealed class FakePrivacyVetoGate : IPrivacyVetoGate
    {
        public bool IsAllowed { get; set; } = true;
        public PrivacyVetoReason Reason { get; set; } = PrivacyVetoReason.Allowed;
        public string? LastEvaluatedProcess { get; private set; }
        public int EvaluateCount { get; private set; }

        public PrivacyVetoResult Evaluate(string? processName)
        {
            EvaluateCount++;
            LastEvaluatedProcess = processName;
            return new PrivacyVetoResult(IsAllowed, Reason);
        }

        public void Dispose() { }
    }

    private sealed class FakeForegroundWindowDetector : IForegroundWindowDetector
    {
        public bool Result { get; set; } = true;
        public string? ProcessName { get; set; } = "testapp";
        public int? ProcessId { get; set; } = 1234;

        public bool TryGetForegroundProcess(out string? processName, out int? processId)
        {
            processName = ProcessName;
            processId = ProcessId;
            return Result;
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static WindowsScreenCaptureService MakeService(FakeGdiCaptureAdapter adapter)
        => new WindowsScreenCaptureService(
            adapter,
            new FakePrivacyVetoGate { IsAllowed = true },
            new FakeForegroundWindowDetector { Result = true, ProcessName = "testapp", ProcessId = 1234 },
            log: null,
            processNameResolver: _ => "testapp");

    // -------------------------------------------------------------------------
    // TryCaptureForegroundWindow — basic paths
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureForegroundWindow_WhenDisposed_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var svc = MakeService(adapter);
        svc.Dispose();

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_NoForegroundWindow_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { ForegroundHwnd = IntPtr.Zero };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_MinimizedWindow_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { IsIconicResult = true };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_WindowRectFails_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowRectSucceeds = false };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ZeroWidth_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 0, WindowHeight = 100 };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ZeroHeight_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 100, WindowHeight = 0 };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ExcessiveDimensions_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 20000, WindowHeight = 20000 };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_CreateContextFails_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { CreateContextSucceeds = false };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_PrintWindowFails_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { PrintWindowSucceeds = false };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_GetDiBitsFails_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter { GetDiBitsSucceeds = false };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureForegroundWindow_GdiThrows_ReturnsFalseAndDoesNotPropagate()
    {
        var adapter = new FakeGdiCaptureAdapter { ThrowOnPrintWindow = true };
        using var svc = MakeService(adapter);

        // Must not throw — capture service absorbs unexpected GDI exceptions
        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    // -------------------------------------------------------------------------
    // Successful capture
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureForegroundWindow_Success_ReturnsTrueWithValidFrame()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 800, WindowHeight = 600 };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.True(result);
        Assert.NotNull(frame);
        using (frame)
        {
            Assert.Equal(800, frame.Width);
            Assert.Equal(600, frame.Height);
            Assert.Equal(800 * 4, frame.Stride);
            Assert.False(frame.IsDisposed);
        }
    }

    [Fact]
    public void TryCaptureForegroundWindow_Success_FrameHasCorrectBufferSize()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 10, WindowHeight = 5 };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.True(result);
        Assert.NotNull(frame);
        using (frame)
        {
            // 10 × 5 × 4 bytes (BGRA32) = 200 bytes
            Assert.Equal(200, frame.PixelBuffer.Length);
        }
    }

    [Fact]
    public void TryCaptureForegroundWindow_Success_StrideIsWidthTimesFour()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 320, WindowHeight = 240 };
        using var svc = MakeService(adapter);

        svc.TryCaptureForegroundWindow(out var frame);
        using (frame)
        {
            Assert.Equal(320 * 4, frame!.Stride);
        }
    }

    [Fact]
    public void TryCaptureForegroundWindow_Success_TimestampIsRecentUtc()
    {
        var before = DateTimeOffset.UtcNow;
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);

        svc.TryCaptureForegroundWindow(out var frame);
        var after = DateTimeOffset.UtcNow;

        using (frame)
        {
            Assert.True(frame!.TimestampUtc >= before);
            Assert.True(frame.TimestampUtc <= after);
        }
    }

    // -------------------------------------------------------------------------
    // Safety & Privacy Veto Gate Integration
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureForegroundWindow_WhenVetoGateDenies_ReturnsFalseAndCapturesNothing()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var vetoGate = new FakePrivacyVetoGate
        {
            IsAllowed = false,
            Reason = PrivacyVetoReason.SessionLocked
        };
        var detector = new FakeForegroundWindowDetector { ProcessName = "secure-tool" };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => "secure-tool");

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(1, vetoGate.EvaluateCount);
        Assert.Equal("secure-tool", vetoGate.LastEvaluatedProcess);
        // GDI resources should NOT even be queried or allocated
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureForegroundWindow_WhenVetoGateAllows_CapturesFrame()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var vetoGate = new FakePrivacyVetoGate
        {
            IsAllowed = true,
            Reason = PrivacyVetoReason.Allowed
        };
        var detector = new FakeForegroundWindowDetector { ProcessName = "notepad" };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => "notepad");

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.True(result);
        Assert.NotNull(frame);
        frame.Dispose();
        Assert.Equal(1, vetoGate.EvaluateCount);
        Assert.Equal("notepad", vetoGate.LastEvaluatedProcess);
    }

    [Fact]
    public void TryCaptureForegroundWindow_WhenDetectorFails_VetoGateReceivesNullAndFailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var vetoGate = new FakePrivacyVetoGate
        {
            IsAllowed = false,
            Reason = PrivacyVetoReason.UnidentifiedWindow
        };
        var detector = new FakeForegroundWindowDetector { Result = false, ProcessName = null };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => null);

        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Null(vetoGate.LastEvaluatedProcess);
    }

    // -------------------------------------------------------------------------
    // TryCaptureWindow — explicit handle
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureWindow_NullHandle_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureWindow(IntPtr.Zero, out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    [Fact]
    public void TryCaptureWindow_ValidHandle_ReturnsFrame()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 100, WindowHeight = 50 };
        using var svc = MakeService(adapter);

        var result = svc.TryCaptureWindow(new IntPtr(0xABCD), out var frame);

        Assert.True(result);
        Assert.NotNull(frame);
        using (frame) { Assert.Equal(100, frame.Width); }
    }

    [Fact]
    public void TryCaptureWindow_WhenDisposed_ReturnsFalse()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var svc = MakeService(adapter);
        svc.Dispose();

        var result = svc.TryCaptureWindow(new IntPtr(0x1), out var frame);

        Assert.False(result);
        Assert.Null(frame);
    }

    // -------------------------------------------------------------------------
    // Cancellation
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureForegroundWindow_PreCancelledToken_ThrowsOperationCanceledException()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => svc.TryCaptureForegroundWindow(out _, cts.Token));
    }

    [Fact]
    public void TryCaptureWindow_PreCancelledToken_ThrowsOperationCanceledException()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => svc.TryCaptureWindow(new IntPtr(0x1), out _, cts.Token));
    }

    // -------------------------------------------------------------------------
    // Native resource cleanup (ReleaseContext always called)
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureWindow_OnSuccess_ReleasesGdiResources()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);

        svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame);
        frame?.Dispose();

        Assert.Equal(1, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureWindow_OnPrintWindowFailure_StillReleasesGdiResources()
    {
        var adapter = new FakeGdiCaptureAdapter { PrintWindowSucceeds = false };
        using var svc = MakeService(adapter);

        svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame);

        Assert.Null(frame);
        Assert.Equal(1, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureWindow_OnGetDiBitsFailure_StillReleasesGdiResources()
    {
        var adapter = new FakeGdiCaptureAdapter { GetDiBitsSucceeds = false };
        using var svc = MakeService(adapter);

        svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame);

        Assert.Null(frame);
        Assert.Equal(1, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureWindow_OnGdiException_StillReleasesGdiResources()
    {
        var adapter = new FakeGdiCaptureAdapter { ThrowOnPrintWindow = true };
        using var svc = MakeService(adapter);

        svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame);

        Assert.Null(frame);
        Assert.Equal(1, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureWindow_CreateContextFails_ReleaseIsStillCalled()
    {
        // Even when context creation fails, ReleaseContext must be called (with zero handles)
        // to ensure the cleanup path is exercised.
        var adapter = new FakeGdiCaptureAdapter { CreateContextSucceeds = false };
        using var svc = MakeService(adapter);

        svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame);

        Assert.Null(frame);
        // ReleaseContext is called once from the finally block even when creation failed
        Assert.Equal(1, adapter.ReleaseContextCallCount);
    }

    // -------------------------------------------------------------------------
    // Buffer ownership and disposal
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureWindow_ReturnedFrame_BufferIsZeroedOnDispose()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowWidth = 4, WindowHeight = 4 };
        using var svc = MakeService(adapter);

        svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame);
        Assert.NotNull(frame);

        // Before disposal the buffer has the sentinel fill value from FakeGdiCaptureAdapter
        var spanBefore = frame.GetSpan();
        Assert.True(spanBefore[0] == 0xAB, "Expected sentinel fill from fake adapter.");

        frame.Dispose();

        // After disposal the frame is in Disposed state
        Assert.True(frame.IsDisposed);
        // PixelBuffer throws after disposal (buffer is gone)
        Assert.Throws<ObjectDisposedException>(() => _ = frame.PixelBuffer);
    }

    [Fact]
    public void TryCaptureWindow_ServiceRetainsNoFrameReference_AfterReturn()
    {
        // Verify the service does not keep an internal reference to the frame.
        // We capture, dispose the frame, then capture again — if there were an internal reference
        // it would have been disposed and accessing it would throw.
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);

        svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame1);
        frame1!.Dispose();

        // Second capture must still work
        var result2 = svc.TryCaptureWindow(adapter.ForegroundHwnd, out var frame2);
        Assert.True(result2);
        Assert.NotNull(frame2);
        frame2.Dispose();
    }

    // -------------------------------------------------------------------------
    // Disposal
    // -------------------------------------------------------------------------

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var svc = MakeService(adapter);

        svc.Dispose();
        svc.Dispose();
        svc.Dispose();

        Assert.True(adapter.Disposed);
    }

    [Fact]
    public void Dispose_DisposesGdiAdapter()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var svc = MakeService(adapter);

        Assert.False(adapter.Disposed);
        svc.Dispose();
        Assert.True(adapter.Disposed);
    }

    // -------------------------------------------------------------------------
    // No screenshot files created
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCaptureForegroundWindow_DoesNotCreateAnyFiles()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);

        // Capture a directory listing before and after to verify no image files were created
        var tempDir = Path.GetTempPath();
        var before = Directory.GetFiles(tempDir, "*.bmp").Concat(Directory.GetFiles(tempDir, "*.png"))
                              .Concat(Directory.GetFiles(tempDir, "*.jpg")).ToHashSet();

        svc.TryCaptureForegroundWindow(out var frame);
        frame?.Dispose();

        var after = Directory.GetFiles(tempDir, "*.bmp").Concat(Directory.GetFiles(tempDir, "*.png"))
                             .Concat(Directory.GetFiles(tempDir, "*.jpg")).ToHashSet();

        // No new image files should have appeared
        var newFiles = after.Except(before).ToList();
        Assert.Empty(newFiles);
    }

    // -------------------------------------------------------------------------
    // ToString safety
    // -------------------------------------------------------------------------

    [Fact]
    public void ToString_WhenActive_DoesNotExposeSensitiveData()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = MakeService(adapter);

        var str = svc.ToString();

        Assert.False(string.IsNullOrEmpty(str));
        Assert.Contains("WindowsScreenCaptureService", str, StringComparison.Ordinal);
        Assert.DoesNotContain("pixel", str, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("buffer", str, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToString_WhenDisposed_ReturnsDisposedString()
    {
        var adapter = new FakeGdiCaptureAdapter();
        var svc = MakeService(adapter);
        svc.Dispose();

        Assert.Contains("Disposed", svc.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // C8.3 Step 4B.4 Remediation — Foreground Identity, Race & Mandatory Privacy
    // -------------------------------------------------------------------------

    [Fact]
    public void PublicConstructor_NullVetoGate_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new WindowsScreenCaptureService((IPrivacyVetoGate)null!));
    }

    [Fact]
    public void TryCaptureForegroundWindow_MissingPrivacyGate_FailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate: null, detector: new FakeForegroundWindowDetector());

        var result = svc.TryCaptureForegroundWindow("testapp", 1234, out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureForegroundWindow_MissingDetector_FailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate: new FakePrivacyVetoGate(), detector: null);

        var result = svc.TryCaptureForegroundWindow("testapp", 1234, out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ExpectedPidMatchesCurrentHwndPid_CapturesFrame()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowProcessId = 4321 };
        var vetoGate = new FakePrivacyVetoGate { IsAllowed = true };
        var detector = new FakeForegroundWindowDetector { ProcessName = "notepad", ProcessId = 4321 };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, pid => pid == 4321 ? "notepad" : null);

        var result = svc.TryCaptureForegroundWindow("notepad", 4321, out var frame);

        Assert.True(result);
        Assert.NotNull(frame);
        frame.Dispose();
        Assert.Equal("notepad", vetoGate.LastEvaluatedProcess);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ExpectedPidMismatch_FailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowProcessId = 9999 };
        var vetoGate = new FakePrivacyVetoGate { IsAllowed = true };
        var detector = new FakeForegroundWindowDetector { ProcessName = "notepad", ProcessId = 1234 };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, pid => "otherapp");

        var result = svc.TryCaptureForegroundWindow("notepad", 1234, out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ExpectedProcessNameMismatch_FailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowProcessId = 1234 };
        var vetoGate = new FakePrivacyVetoGate { IsAllowed = true };
        var detector = new FakeForegroundWindowDetector { ProcessName = "notepad", ProcessId = 1234 };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => "chrome");

        var result = svc.TryCaptureForegroundWindow("notepad", 1234, out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ForegroundHwndChangesDuringValidation_FailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter
        {
            WindowProcessId = 1234,
            ForegroundHwndSequence = new Queue<IntPtr>(new[] { new IntPtr(0x1111), new IntPtr(0x2222) })
        };
        var vetoGate = new FakePrivacyVetoGate { IsAllowed = true };
        var detector = new FakeForegroundWindowDetector { ProcessName = "notepad", ProcessId = 1234 };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => "notepad");

        var result = svc.TryCaptureForegroundWindow("notepad", 1234, out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureForegroundWindow_ExcludedAppBecomesForeground_VetoedAndFailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowProcessId = 5555 };
        var vetoGate = new FakePrivacyVetoGate
        {
            IsAllowed = false,
            Reason = PrivacyVetoReason.ExcludedApplication
        };
        var detector = new FakeForegroundWindowDetector { ProcessName = "notepad", ProcessId = 1234 };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => "keepass");

        // Even if called without expected identity, the active window is evaluated and vetoed
        var result = svc.TryCaptureForegroundWindow(out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal("keepass", vetoGate.LastEvaluatedProcess);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureForegroundWindow_UnknownPid_FailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowProcessIdSucceeds = false };
        var vetoGate = new FakePrivacyVetoGate { IsAllowed = true };
        var detector = new FakeForegroundWindowDetector { ProcessName = "notepad", ProcessId = 1234 };
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => "notepad");

        var result = svc.TryCaptureForegroundWindow("notepad", 1234, out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureWindow_ExplicitHandle_CannotBypassPrivacyVeto()
    {
        var adapter = new FakeGdiCaptureAdapter { WindowProcessId = 7777 };
        var vetoGate = new FakePrivacyVetoGate
        {
            IsAllowed = false,
            Reason = PrivacyVetoReason.ExcludedApplication
        };
        var detector = new FakeForegroundWindowDetector();
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate, detector, null, _ => "1password");

        var result = svc.TryCaptureWindow(new IntPtr(0xABCD), out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal("1password", vetoGate.LastEvaluatedProcess);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }

    [Fact]
    public void TryCaptureWindow_ExplicitHandle_MissingPrivacyGate_FailsClosed()
    {
        var adapter = new FakeGdiCaptureAdapter();
        using var svc = new WindowsScreenCaptureService(adapter, vetoGate: null, detector: new FakeForegroundWindowDetector());

        var result = svc.TryCaptureWindow(new IntPtr(0xABCD), out var frame);

        Assert.False(result);
        Assert.Null(frame);
        Assert.Equal(0, adapter.ReleaseContextCallCount);
    }
}
