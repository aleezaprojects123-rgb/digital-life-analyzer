namespace Dla.Agent.Activity.Ocr;

/// <summary>
/// Transient in-memory container for text extracted via <see cref="IOcrService"/>.
/// Holds extracted text for immediate downstream categorization and releases references upon disposal.
/// 
/// Privacy notice:
/// In .NET, System.String instances are immutable and managed by the garbage collector;
/// disposing this result clears the internal references to allow prompt garbage collection,
/// but does not guarantee cryptographic zeroing of string memory.
/// Raw OCR text must NEVER be persisted to disk, database, logs, or telemetry.
/// </summary>
public sealed class OcrResult : IDisposable
{
    private string? _text;
    private IReadOnlyList<string>? _lines;
    private bool _disposed;

    /// <summary>Extracted full text. Throws <see cref="ObjectDisposedException"/> if disposed.</summary>
    public string Text
    {
        get
        {
            ThrowIfDisposed();
            return _text ?? string.Empty;
        }
    }

    /// <summary>Extracted lines of text. Throws <see cref="ObjectDisposedException"/> if disposed.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            ThrowIfDisposed();
            return _lines ?? Array.Empty<string>();
        }
    }

    /// <summary>Whether this result has no readable text.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(_text);

    /// <summary>UTC timestamp when OCR was performed.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Whether this result has been disposed.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// Constructs a transient OCR result.
    /// </summary>
    /// <param name="text">The full extracted text. Avoids extra copying.</param>
    /// <param name="lines">Optional line breakdown. Avoids extra copying.</param>
    /// <param name="timestampUtc">Optional timestamp. Defaults to UTC now.</param>
    public OcrResult(string? text, IReadOnlyList<string>? lines = null, DateTimeOffset? timestampUtc = null)
    {
        _text = text ?? string.Empty;
        _lines = lines;
        TimestampUtc = timestampUtc ?? DateTimeOffset.UtcNow;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(OcrResult), "OcrResult has already been disposed and its text references released.");
    }

    /// <summary>
    /// Releases references to extracted text and lines to allow prompt garbage collection.
    /// Idempotent; safe to call repeatedly.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _text = null;
        _lines = null;
    }

    /// <summary>
    /// Diagnostic string containing length and line count metadata.
    /// Never outputs or logs raw OCR text.
    /// </summary>
    public override string ToString()
    {
        return _disposed
            ? "OcrResult [Disposed]"
            : $"OcrResult [Length={_text?.Length ?? 0}, Lines={_lines?.Count ?? 0}, Timestamp={TimestampUtc:O}]";
    }
}
