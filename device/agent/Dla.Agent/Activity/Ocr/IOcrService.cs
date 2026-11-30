using Dla.Agent.Activity.Capture;

namespace Dla.Agent.Activity.Ocr;

/// <summary>
/// Abstraction for local, in-memory optical character recognition (OCR).
/// Recognizes text from temporary <see cref="CapturedFrame"/> instances without persisting to disk, database, or network.
/// </summary>
public interface IOcrService : IDisposable
{
    /// <summary>
    /// Performs local OCR on the given in-memory frame.
    /// Returns null if recognition fails or the frame contains no detectable text.
    /// Caller is responsible for disposing the returned <see cref="OcrResult"/>.
    /// </summary>
    /// <param name="frame">The in-memory captured frame. Must not be disposed.</param>
    /// <param name="cancellationToken">Cancellation token to abort in-flight OCR.</param>
    /// <exception cref="ObjectDisposedException">Thrown if <paramref name="frame"/> is already disposed.</exception>
    /// <exception cref="OperationCanceledException">Thrown if <paramref name="cancellationToken"/> is cancelled.</exception>
    Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken = default);
}
