using Dla.Agent.Activity.Capture;

namespace Dla.Agent.Activity.Ocr;

/// <summary>
/// Production Windows OCR service implementing <see cref="IOcrService"/> using the Windows built-in OCR engine.
/// Operates strictly in-memory on supplied <see cref="CapturedFrame"/> instances.
/// Never writes images or OCR text to disk, database, logs, or telemetry.
/// </summary>
public sealed class WindowsOcrService : IOcrService
{
    private readonly IOcrEngineAdapter _engineAdapter;
    private readonly IAgentLog? _log;
    private bool _disposed;
    private bool _unavailableLogged;

    /// <summary>Whether the OCR service is initialized, available, and not disposed.</summary>
    public bool IsAvailable => !_disposed && _engineAdapter.IsAvailable;

    /// <summary>Active OCR BCP-47 language tag, or null if unavailable or disposed.</summary>
    public string? LanguageTag => !_disposed ? _engineAdapter.LanguageTag : null;

    /// <summary>Whether this service instance has been disposed.</summary>
    public bool IsDisposed => _disposed;

    public WindowsOcrService(IAgentLog? log = null)
        : this(new WindowsNativeOcrEngineAdapter(log), log)
    {
    }

    internal WindowsOcrService(IOcrEngineAdapter engineAdapter, IAgentLog? log = null)
    {
        _engineAdapter = engineAdapter ?? throw new ArgumentNullException(nameof(engineAdapter));
        _log = log;
    }

    /// <inheritdoc/>
    public async Task<OcrResult?> RecognizeAsync(CapturedFrame frame, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.IsDisposed)
            throw new ObjectDisposedException(nameof(frame), "Cannot perform OCR on a disposed CapturedFrame.");

        cancellationToken.ThrowIfCancellationRequested();

        if (!_engineAdapter.IsAvailable)
        {
            if (!_unavailableLogged)
            {
                _unavailableLogged = true;
                _log?.Write("Windows OCR is not available on this system. Recognition skipped.");
            }
            return null;
        }

        try
        {
            return await _engineAdapter.RecognizeAsync(frame, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Log sanitized diagnostic; never log frame pixels or extracted text
            _log?.Write($"Windows OCR recognition failed ({ex.GetType().Name}).");
            return null;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(WindowsOcrService), "WindowsOcrService has already been disposed.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engineAdapter.Dispose();
    }

    public override string ToString()
    {
        return _disposed
            ? "WindowsOcrService [Disposed]"
            : $"WindowsOcrService [Available={IsAvailable}, Language={LanguageTag ?? "None"}]";
    }
}
