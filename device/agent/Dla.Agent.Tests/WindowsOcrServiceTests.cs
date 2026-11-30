using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Ocr;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for <see cref="WindowsOcrService"/>.
/// All tests use a fake <see cref="IOcrEngineAdapter"/> so no real Windows OCR engine or language packs are required.
/// </summary>
public sealed class WindowsOcrServiceTests
{
    // -------------------------------------------------------------------------
    // Fake adapter
    // -------------------------------------------------------------------------

    private sealed class FakeOcrEngineAdapter : IOcrEngineAdapter
    {
        public bool IsAvailable { get; set; } = true;
        public string? LanguageTag { get; set; } = "en-US";
        public OcrResult? ResultToReturn { get; set; }
        public bool ThrowOnRecognize { get; set; }
        public bool CancelOnRecognize { get; set; }
        public bool Disposed { get; private set; }

        public Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (ThrowOnRecognize)
                throw new InvalidOperationException("Simulated OCR failure");
            if (CancelOnRecognize)
                throw new OperationCanceledException(ct);
            return Task.FromResult(ResultToReturn);
        }

        public void Dispose() => Disposed = true;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static CapturedFrame MakeFrame(int width = 4, int height = 4)
    {
        var buf = new byte[width * height * 4];
        return new CapturedFrame(width, height, buf);
    }

    private static WindowsOcrService MakeService(FakeOcrEngineAdapter adapter)
        => new WindowsOcrService(adapter);

    // -------------------------------------------------------------------------
    // Construction / basic state
    // -------------------------------------------------------------------------

    [Fact]
    public void WindowsOcrService_Initialization_WhenEngineAvailable_IsAvailableTrue()
    {
        var adapter = new FakeOcrEngineAdapter { IsAvailable = true };
        using var svc = MakeService(adapter);

        Assert.True(svc.IsAvailable);
        Assert.Equal("en-US", svc.LanguageTag);
        Assert.False(svc.IsDisposed);
    }

    [Fact]
    public void WindowsOcrService_Initialization_WhenEngineUnavailable_IsAvailableFalse()
    {
        var adapter = new FakeOcrEngineAdapter { IsAvailable = false, LanguageTag = null };
        using var svc = MakeService(adapter);

        Assert.False(svc.IsAvailable);
        Assert.Null(svc.LanguageTag);
    }

    [Fact]
    public void WindowsOcrService_ToString_DoesNotExposeOcrText()
    {
        var adapter = new FakeOcrEngineAdapter { LanguageTag = "en-US" };
        using var svc = MakeService(adapter);

        var str = svc.ToString();

        // Must not be null/empty
        Assert.False(string.IsNullOrEmpty(str));
        // Must not contain any recognised text
        Assert.DoesNotContain("hello", str, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", str, StringComparison.OrdinalIgnoreCase);
        // Must contain diagnostic keywords
        Assert.Contains("WindowsOcrService", str, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsOcrService_ToString_WhenDisposed_ReturnsDisposedString()
    {
        var adapter = new FakeOcrEngineAdapter();
        var svc = MakeService(adapter);
        svc.Dispose();

        var str = svc.ToString();

        Assert.Contains("Disposed", str, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // Frame validation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task WindowsOcrService_NullFrame_ThrowsArgumentNullException()
    {
        var adapter = new FakeOcrEngineAdapter();
        using var svc = MakeService(adapter);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => svc.RecognizeAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task WindowsOcrService_DisposedFrame_ThrowsObjectDisposedException()
    {
        var adapter = new FakeOcrEngineAdapter();
        using var svc = MakeService(adapter);

        var frame = MakeFrame();
        frame.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => svc.RecognizeAsync(frame, CancellationToken.None));
    }

    [Fact]
    public async Task WindowsOcrService_DisposedService_ThrowsObjectDisposedException()
    {
        var adapter = new FakeOcrEngineAdapter();
        var svc = MakeService(adapter);
        svc.Dispose();

        using var frame = MakeFrame();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => svc.RecognizeAsync(frame, CancellationToken.None));
    }

    // -------------------------------------------------------------------------
    // Availability guard
    // -------------------------------------------------------------------------

    [Fact]
    public async Task WindowsOcrService_WhenEngineUnavailable_ReturnsNull()
    {
        var adapter = new FakeOcrEngineAdapter { IsAvailable = false };
        using var svc = MakeService(adapter);

        using var frame = MakeFrame();
        var result = await svc.RecognizeAsync(frame, CancellationToken.None);

        Assert.Null(result);
    }

    // -------------------------------------------------------------------------
    // Recognition paths
    // -------------------------------------------------------------------------

    [Fact]
    public async Task WindowsOcrService_Recognition_ReturnsOcrResult()
    {
        var expected = new OcrResult("Hello world", new[] { "Hello world" });
        var adapter = new FakeOcrEngineAdapter { ResultToReturn = expected };
        using var svc = MakeService(adapter);

        using var frame = MakeFrame();
        var result = await svc.RecognizeAsync(frame, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Hello world", result.Text);
        Assert.Single(result.Lines);

        expected.Dispose();
    }

    [Fact]
    public async Task WindowsOcrService_EmptyRecognition_ReturnsEmptyOcrResult()
    {
        var emptyResult = new OcrResult(string.Empty, Array.Empty<string>());
        var adapter = new FakeOcrEngineAdapter { ResultToReturn = emptyResult };
        using var svc = MakeService(adapter);

        using var frame = MakeFrame();
        var result = await svc.RecognizeAsync(frame, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result.IsEmpty);
        Assert.Empty(result.Lines);

        emptyResult.Dispose();
    }

    [Fact]
    public async Task WindowsOcrService_AdapterReturnsNull_ReturnsNull()
    {
        var adapter = new FakeOcrEngineAdapter { ResultToReturn = null };
        using var svc = MakeService(adapter);

        using var frame = MakeFrame();
        var result = await svc.RecognizeAsync(frame, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task WindowsOcrService_RecognitionFailure_ReturnsNull_AndLogsTypeOnly()
    {
        var adapter = new FakeOcrEngineAdapter { ThrowOnRecognize = true };
        // Pass a simple log collector to verify only the exception type is logged
        var logLines = new List<string>();
        var log = new TestAgentLog(logLines);
        var svc = new WindowsOcrService(adapter, log);
        using (svc)
        {
            using var frame = MakeFrame();
            var result = await svc.RecognizeAsync(frame, CancellationToken.None);

            Assert.Null(result);
            // At least one log entry should mention the exception type name but not any raw text
            Assert.True(logLines.Count > 0, "Expected at least one log line on recognition failure.");
            foreach (var line in logLines)
            {
                Assert.DoesNotContain("Hello", line, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret", line, StringComparison.OrdinalIgnoreCase);
                // The exception type name should appear
                Assert.Contains("InvalidOperationException", line, StringComparison.Ordinal);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Cancellation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task WindowsOcrService_Cancellation_ThrowsOperationCanceledException()
    {
        var adapter = new FakeOcrEngineAdapter { CancelOnRecognize = true };
        using var svc = MakeService(adapter);
        using var cts = new CancellationTokenSource();

        using var frame = MakeFrame();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => svc.RecognizeAsync(frame, cts.Token));
    }

    [Fact]
    public async Task WindowsOcrService_PreCancelledToken_ThrowsOperationCanceledException()
    {
        var adapter = new FakeOcrEngineAdapter();
        using var svc = MakeService(adapter);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        using var frame = MakeFrame();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => svc.RecognizeAsync(frame, cts.Token));
    }

    // -------------------------------------------------------------------------
    // Disposal
    // -------------------------------------------------------------------------

    [Fact]
    public void WindowsOcrService_Dispose_IsIdempotent()
    {
        var adapter = new FakeOcrEngineAdapter();
        var svc = MakeService(adapter);

        // Should not throw on repeated disposal
        svc.Dispose();
        svc.Dispose();
        svc.Dispose();

        Assert.True(svc.IsDisposed);
    }

    [Fact]
    public void WindowsOcrService_DisposesEngineAdapter_OnDispose()
    {
        var adapter = new FakeOcrEngineAdapter();
        var svc = MakeService(adapter);

        Assert.False(adapter.Disposed);
        svc.Dispose();
        Assert.True(adapter.Disposed);
    }

    [Fact]
    public void WindowsOcrService_AfterDispose_IsAvailableFalse()
    {
        var adapter = new FakeOcrEngineAdapter { IsAvailable = true };
        var svc = MakeService(adapter);
        svc.Dispose();

        Assert.False(svc.IsAvailable);
        Assert.Null(svc.LanguageTag);
    }

    // -------------------------------------------------------------------------
    // Privacy / no persistence
    // -------------------------------------------------------------------------

    [Fact]
    public void WindowsOcrService_OcrResult_IsNotSerializable()
    {
        // OcrResult must not carry [Serializable] — raw OCR text must never be serialized
        Assert.False(typeof(OcrResult).IsSerializable,
            "OcrResult must not be marked [Serializable]; it carries sensitive extracted text.");
    }

    [Fact]
    public async Task WindowsOcrService_ToString_NeverContainsRecognizedText()
    {
        const string sensitiveText = "SENSITIVE_CONTENT_12345";
        var ocrResult = new OcrResult(sensitiveText);
        var adapter = new FakeOcrEngineAdapter { ResultToReturn = ocrResult };
        using var svc = MakeService(adapter);

        using var frame = MakeFrame();
        _ = await svc.RecognizeAsync(frame, CancellationToken.None);

        // Service ToString must never leak the OCR text
        var str = svc.ToString();
        Assert.DoesNotContain(sensitiveText, str, StringComparison.OrdinalIgnoreCase);

        ocrResult.Dispose();
    }

    // -------------------------------------------------------------------------
    // Helper: minimal IAgentLog implementation for capturing log output
    // -------------------------------------------------------------------------

    private sealed class TestAgentLog : IAgentLog
    {
        private readonly List<string> _lines;
        public TestAgentLog(List<string> lines) => _lines = lines;
        public void Write(string message) => _lines.Add(message);
    }
}
