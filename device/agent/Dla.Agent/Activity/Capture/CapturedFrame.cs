namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Transient in-memory representation of a captured window frame.
/// Holds raw 32-bit pixel data (BGRA) in memory only; never serialized, never written to disk, and never logged.
/// On disposal, the mutable pixel buffer is actively zeroed to prevent lingering pixel data in RAM.
/// </summary>
public sealed class CapturedFrame : IDisposable
{
    private byte[]? _pixelBuffer;
    private bool _disposed;

    /// <summary>Width in pixels. Must be greater than zero.</summary>
    public int Width { get; }

    /// <summary>Height in pixels. Must be greater than zero.</summary>
    public int Height { get; }

    /// <summary>Byte stride per row (bytes per scanline). Must be >= Width * 4.</summary>
    public int Stride { get; }

    /// <summary>UTC timestamp when the frame was captured.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Whether the frame has been disposed.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// Read-only view of the in-memory pixel buffer.
    /// Throws <see cref="ObjectDisposedException"/> if the frame has been disposed.
    /// </summary>
    public ReadOnlyMemory<byte> PixelBuffer
    {
        get
        {
            ThrowIfDisposed();
            return _pixelBuffer;
        }
    }

    /// <summary>
    /// Constructs a new in-memory captured frame wrapping the provided pixel buffer.
    /// Ownership of <paramref name="pixelBuffer"/> is transferred to this frame;
    /// the buffer will be overwritten with zeroes on disposal.
    /// </summary>
    /// <param name="width">Width in pixels (positive).</param>
    /// <param name="height">Height in pixels (positive).</param>
    /// <param name="pixelBuffer">Raw pixel buffer (BGRA32). Must not be null and must be at least stride * height in size.</param>
    /// <param name="stride">Row stride in bytes. If 0, defaults to width * 4.</param>
    /// <param name="timestampUtc">Optional timestamp. Defaults to UTC now.</param>
    public CapturedFrame(
        int width,
        int height,
        byte[] pixelBuffer,
        int stride = 0,
        DateTimeOffset? timestampUtc = null)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be greater than zero.");
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be greater than zero.");
        ArgumentNullException.ThrowIfNull(pixelBuffer);

        var actualStride = stride > 0 ? stride : width * 4;
        if (actualStride < width * 4)
            throw new ArgumentException("Stride cannot be less than width * 4 bytes for 32-bit pixels.", nameof(stride));

        var requiredBytes = (long)actualStride * height;
        if (pixelBuffer.Length < requiredBytes)
            throw new ArgumentException($"Pixel buffer length ({pixelBuffer.Length}) is smaller than required ({requiredBytes}) for {width}x{height} with stride {actualStride}.", nameof(pixelBuffer));

        Width = width;
        Height = height;
        Stride = actualStride;
        _pixelBuffer = pixelBuffer;
        TimestampUtc = timestampUtc ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Returns a read-only span over the pixel buffer.
    /// Throws <see cref="ObjectDisposedException"/> if the frame has been disposed.
    /// </summary>
    public ReadOnlySpan<byte> GetSpan()
    {
        ThrowIfDisposed();
        return _pixelBuffer;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(CapturedFrame), "CapturedFrame has already been disposed and its pixel buffer cleared.");
    }

    /// <summary>
    /// Deterministically zeroes the underlying pixel buffer and releases the reference.
    /// Idempotent; safe to call repeatedly.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_pixelBuffer != null)
        {
            Array.Clear(_pixelBuffer, 0, _pixelBuffer.Length);
            _pixelBuffer = null;
        }
    }

    /// <summary>
    /// Diagnostic string containing dimension and timestamp metadata.
    /// Never outputs or logs raw pixel data.
    /// </summary>
    public override string ToString()
    {
        return _disposed
            ? "CapturedFrame [Disposed]"
            : $"CapturedFrame [Width={Width}, Height={Height}, Stride={Stride}, Timestamp={TimestampUtc:O}]";
    }
}
