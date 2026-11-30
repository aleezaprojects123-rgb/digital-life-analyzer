using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Ocr;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for C8.3 core in-memory capture and OCR models and abstractions.
/// Verifies deterministic disposal, safe memory zeroing, lack of persistence, and cancellation behavior.
/// </summary>
public class ActivityCaptureModelTests
{
    // ── CapturedFrame: Construction & Validation ─────────────────────────────

    [Fact]
    public void CapturedFrame_Construction_ValidParameters_Succeeds()
    {
        var width = 100;
        var height = 50;
        var buffer = new byte[width * 4 * height];
        buffer[0] = 0xAA;
        var timestamp = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

        using var frame = new CapturedFrame(width, height, buffer, stride: width * 4, timestampUtc: timestamp);

        Assert.Equal(width, frame.Width);
        Assert.Equal(height, frame.Height);
        Assert.Equal(width * 4, frame.Stride);
        Assert.Equal(timestamp, frame.TimestampUtc);
        Assert.False(frame.IsDisposed);
        Assert.Equal(buffer.Length, frame.PixelBuffer.Length);
        Assert.Equal(0xAA, frame.GetSpan()[0]);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(10, 0)]
    [InlineData(10, -5)]
    public void CapturedFrame_Construction_InvalidDimensions_ThrowsArgumentOutOfRangeException(int width, int height)
    {
        var buffer = new byte[1000];
        Assert.Throws<ArgumentOutOfRangeException>(() => new CapturedFrame(width, height, buffer));
    }

    [Fact]
    public void CapturedFrame_Construction_NullBuffer_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new CapturedFrame(10, 10, null!));
    }

    [Fact]
    public void CapturedFrame_Construction_BufferTooSmall_ThrowsArgumentException()
    {
        var buffer = new byte[10]; // Requires at least 10 * 10 * 4 = 400 bytes
        Assert.Throws<ArgumentException>(() => new CapturedFrame(10, 10, buffer));
    }

    [Fact]
    public void CapturedFrame_Construction_StrideSmallerThanWidthTimes4_ThrowsArgumentException()
    {
        var buffer = new byte[1000];
        Assert.Throws<ArgumentException>(() => new CapturedFrame(10, 10, buffer, stride: 30)); // 30 < 40
    }

    // ── CapturedFrame: Deterministic Disposal & Memory Zeroing ────────────────

    [Fact]
    public void CapturedFrame_Dispose_ZeroesPixelBufferMemory()
    {
        var buffer = new byte[400];
        Array.Fill(buffer, (byte)0xFF);

        var frame = new CapturedFrame(10, 10, buffer);
        Assert.Equal(0xFF, buffer[0]);
        Assert.Equal(0xFF, buffer[399]);

        frame.Dispose();

        Assert.True(frame.IsDisposed);
        // The underlying buffer passed into the frame must be actively overwritten with zeroes
        Assert.Equal(0x00, buffer[0]);
        Assert.Equal(0x00, buffer[399]);
    }

    [Fact]
    public void CapturedFrame_Dispose_IsIdempotent()
    {
        var buffer = new byte[400];
        var frame = new CapturedFrame(10, 10, buffer);

        frame.Dispose();
        frame.Dispose(); // second call must not throw

        Assert.True(frame.IsDisposed);
    }

    [Fact]
    public void CapturedFrame_AccessAfterDispose_ThrowsObjectDisposedException()
    {
        var buffer = new byte[400];
        var frame = new CapturedFrame(10, 10, buffer);
        frame.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = frame.PixelBuffer);
        Assert.Throws<ObjectDisposedException>(() => _ = frame.GetSpan());
    }

    [Fact]
    public void CapturedFrame_ToString_DoesNotExposePixelData()
    {
        var buffer = new byte[400];
        Array.Fill(buffer, (byte)0x7B); // '{'
        using var frame = new CapturedFrame(10, 10, buffer);
        var str = frame.ToString();

        Assert.Contains("Width=10", str);
        Assert.Contains("Height=10", str);
        Assert.DoesNotContain("7B", str);
        Assert.DoesNotContain("123", str); // 0x7B decimal
    }

    // ── OcrResult: Construction, Lifetime & Reference Release ────────────────

    [Fact]
    public void OcrResult_Construction_ValidParameters_Succeeds()
    {
        var text = "Hello Activity";
        var lines = new[] { "Hello", "Activity" };
        var timestamp = new DateTimeOffset(2026, 11, 30, 8, 5, 0, TimeSpan.Zero);

        using var result = new OcrResult(text, lines, timestamp);

        Assert.Equal("Hello Activity", result.Text);
        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("Hello", result.Lines[0]);
        Assert.Equal("Activity", result.Lines[1]);
        Assert.Equal(timestamp, result.TimestampUtc);
        Assert.False(result.IsEmpty);
        Assert.False(result.IsDisposed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void OcrResult_IsEmpty_DetectsEmptyOrWhitespace(string? text)
    {
        using var result = new OcrResult(text);
        Assert.True(result.IsEmpty);
        Assert.Empty(result.Lines);
    }

    [Fact]
    public void OcrResult_Dispose_IsIdempotent()
    {
        var result = new OcrResult("Sample text");
        result.Dispose();
        result.Dispose(); // second call must not throw

        Assert.True(result.IsDisposed);
    }

    [Fact]
    public void OcrResult_AccessAfterDispose_ThrowsObjectDisposedException()
    {
        var result = new OcrResult("Secret screen content", new[] { "Secret", "screen", "content" });
        result.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = result.Text);
        Assert.Throws<ObjectDisposedException>(() => _ = result.Lines);
    }

    [Fact]
    public void OcrResult_ToString_DoesNotExposeOcrText()
    {
        using var result = new OcrResult("Confidential banking portal login", new[] { "Confidential" });
        var str = result.ToString();

        // Must never dump the extracted text to strings or logs
        Assert.DoesNotContain("Confidential", str);
        Assert.DoesNotContain("banking", str);
        Assert.Contains("Length=33", str);
        Assert.Contains("Lines=1", str);
    }

    // ── Contract & Interface Behavior (Fakes) ────────────────────────────────

    private sealed class FakeCaptureService : IScreenCaptureService
    {
        public bool ReturnSuccess { get; set; } = true;
        public CapturedFrame? FrameToReturn { get; set; }
        public bool Disposed { get; private set; }

        public bool TryCaptureForegroundWindow(out CapturedFrame? frame, CancellationToken cancellationToken = default)
            => TryCaptureForegroundWindow(null, null, out frame, cancellationToken);

        public bool TryCaptureForegroundWindow(string? expectedProcessName, int? expectedProcessId, out CapturedFrame? frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            frame = ReturnSuccess ? FrameToReturn : null;
            return ReturnSuccess;
        }

        public bool TryCaptureWindow(IntPtr windowHandle, out CapturedFrame? frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            frame = ReturnSuccess ? FrameToReturn : null;
            return ReturnSuccess;
        }

        public void Dispose()
        {
            Disposed = true;
            FrameToReturn?.Dispose();
        }
    }

    private sealed class FakeOcrService : IOcrService
    {
        public OcrResult? ResultToReturn { get; set; }
        public bool Disposed { get; private set; }

        public Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (frame.IsDisposed)
                throw new ObjectDisposedException(nameof(frame));

            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ResultToReturn);
        }

        public void Dispose()
        {
            Disposed = true;
            ResultToReturn?.Dispose();
        }
    }

    [Fact]
    public void ScreenCaptureService_Failure_ReturnsFalseAndNullFrame()
    {
        using var capture = new FakeCaptureService { ReturnSuccess = false };
        var success = capture.TryCaptureForegroundWindow(out var frame);

        Assert.False(success);
        Assert.Null(frame);
    }

    [Fact]
    public async Task OcrService_CancelledToken_ThrowsOperationCanceledException()
    {
        using var buffer = new CapturedFrame(10, 10, new byte[400]);
        using var ocr = new FakeOcrService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => ocr.RecognizeAsync(buffer, cts.Token));
    }

    [Fact]
    public async Task OcrService_DisposedFrame_ThrowsObjectDisposedException()
    {
        var frame = new CapturedFrame(10, 10, new byte[400]);
        frame.Dispose();

        using var ocr = new FakeOcrService();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => ocr.RecognizeAsync(frame));
    }

    [Fact]
    public void Models_HaveNoSerializationSupport()
    {
        // Assert that CapturedFrame and OcrResult have no SerializableAttribute or ISerializable implementation
        var frameType = typeof(CapturedFrame);
        var ocrType = typeof(OcrResult);

        Assert.False(frameType.IsSerializable);
        Assert.False(ocrType.IsSerializable);
        Assert.DoesNotContain(typeof(System.Runtime.Serialization.ISerializable), frameType.GetInterfaces());
        Assert.DoesNotContain(typeof(System.Runtime.Serialization.ISerializable), ocrType.GetInterfaces());
    }
}
