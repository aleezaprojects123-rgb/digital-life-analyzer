using Dla.Agent.Activity.Capture;

namespace Dla.Agent.Activity.Ocr;

/// <summary>
/// Internal adapter decoupling <see cref="WindowsOcrService"/> from the concrete WinRT OCR engine.
/// Allows unit testing all lifecycle, validation, cancellation, and error-handling paths without requiring real Windows OCR.
/// </summary>
internal interface IOcrEngineAdapter : IDisposable
{
    /// <summary>Whether an OCR engine was successfully loaded and is available to recognize text.</summary>
    bool IsAvailable { get; }

    /// <summary>BCP-47 language tag of the active OCR language, or null if unavailable.</summary>
    string? LanguageTag { get; }

    /// <summary>
    /// Performs OCR on the supplied in-memory frame.
    /// Returns null or an <see cref="OcrResult"/>.
    /// </summary>
    Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken);
}
