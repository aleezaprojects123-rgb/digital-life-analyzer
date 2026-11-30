using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using Dla.Agent.Activity.Capture;

namespace Dla.Agent.Activity.Ocr;

/// <summary>
/// Native WinRT adapter for <see cref="Windows.Media.Ocr.OcrEngine"/>.
/// Initializes the OCR engine using the user's preferred installed languages.
/// Converts in-memory <see cref="CapturedFrame"/> pixels to <see cref="SoftwareBitmap"/> without touching disk.
/// Never writes extracted text or images to disk, database, logs, or telemetry.
/// </summary>
internal sealed class WindowsNativeOcrEngineAdapter : IOcrEngineAdapter
{
    private readonly IAgentLog? _log;
    private OcrEngine? _engine;
    private bool _initialized;
    private bool _disposed;
    private readonly object _gate = new();

    public bool IsAvailable
    {
        get
        {
            EnsureInitialized();
            return _engine != null;
        }
    }

    public string? LanguageTag
    {
        get
        {
            EnsureInitialized();
            return _engine?.RecognizerLanguage?.LanguageTag;
        }
    }

    public WindowsNativeOcrEngineAdapter(IAgentLog? log = null)
    {
        _log = log;
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;
        lock (_gate)
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                // Prefer user's installed display/typing languages
                _engine = OcrEngine.TryCreateFromUserProfileLanguages();

                // If user profile language has no OCR pack, try any available installed OCR language
                if (_engine == null)
                {
                    var available = OcrEngine.AvailableRecognizerLanguages;
                    if (available.Count > 0)
                    {
                        _engine = OcrEngine.TryCreateFromLanguage(available[0]);
                    }
                }

                if (_engine != null)
                {
                    _log?.Write($"Windows OCR initialized with language: {_engine.RecognizerLanguage.LanguageTag}.");
                }
                else
                {
                    _log?.Write("Windows OCR unavailable: no supported OCR language packs are installed on this PC.");
                }
            }
            catch (Exception ex)
            {
                _log?.Write($"Windows OCR initialization failed ({ex.GetType().Name}). OCR disabled.");
                _engine = null;
            }
        }
    }

    public async Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        if (_engine == null || _disposed) return null;

        cancellationToken.ThrowIfCancellationRequested();

        // Convert in-memory CapturedFrame bytes to WinRT SoftwareBitmap directly in RAM.
        // No disk files, no temporary paths, no network.
        using var bitmap = CreateSoftwareBitmap(frame);
        if (bitmap == null) return null;

        var ocrOperation = _engine.RecognizeAsync(bitmap);
        using var reg = cancellationToken.Register(() => ocrOperation.Cancel());

        Windows.Media.Ocr.OcrResult? nativeResult;
        try
        {
            nativeResult = await ocrOperation;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (nativeResult == null || string.IsNullOrWhiteSpace(nativeResult.Text))
        {
            return new OcrResult(string.Empty, Array.Empty<string>(), frame.TimestampUtc);
        }

        var lines = new List<string>(nativeResult.Lines.Count);
        foreach (var line in nativeResult.Lines)
        {
            if (!string.IsNullOrWhiteSpace(line.Text))
            {
                lines.Add(line.Text);
            }
        }

        return new OcrResult(nativeResult.Text, lines, frame.TimestampUtc);
    }

    private static SoftwareBitmap? CreateSoftwareBitmap(CapturedFrame frame)
    {
        try
        {
            var span = frame.GetSpan();
            var buffer = CryptographicBuffer.CreateFromByteArray(span.ToArray());
            return SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                frame.Width,
                frame.Height,
                BitmapAlphaMode.Ignore);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _engine = null;
        }
    }
}
