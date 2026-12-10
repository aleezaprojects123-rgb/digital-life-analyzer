using Dla.Agent.Activity.Classification;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Activity.Capture;

/// <summary>
/// Safe transient metadata emitted upon completion of a capture evaluation cycle.
/// Contains minimal process identity, capture diagnostics, and safe classification metadata.
///
/// <para><b>Privacy guarantees:</b>
/// - Never contains screenshot pixel data.
/// - Never contains raw OCR text or extracted words.
/// - Never contains window titles.
/// - Never contains URLs.
/// - Never contains keyboard, mouse, or user input data.
/// - Never persisted to disk, database, or logs.
/// - Not serializable (cannot be serialized to JSON, XML, or binary format).</para>
/// </summary>
public sealed record ActivityCaptureObservation
{
    /// <summary>UTC timestamp when the capture cycle occurred.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Active application process name, or null if vetoed, unknown, or unidentified.</summary>
    public string? ProcessName { get; }

    /// <summary>Privacy veto evaluation result for this cycle.</summary>
    public PrivacyVetoResult PrivacyStatus { get; }

    /// <summary>Whether screen capture was executed and succeeded for this cycle.</summary>
    public bool CaptureSucceeded { get; }

    /// <summary>Whether OCR recognition was executed and succeeded for this cycle.</summary>
    public bool OcrSucceeded { get; }

    /// <summary>Whether OCR detected any readable text characters in the frame.</summary>
    public bool HasText { get; }

    /// <summary>Whether active media playback was observed during this cycle.</summary>
    public bool HasMedia { get; }

    /// <summary>Metadata-only classification computed in memory before disposing OCR text, or null if not classified.</summary>
    public ActivityClassificationResult? Classification { get; }

    public ActivityCaptureObservation(
        DateTimeOffset timestampUtc,
        string? processName,
        PrivacyVetoResult privacyStatus,
        bool captureSucceeded,
        bool ocrSucceeded,
        bool hasText,
        ActivityClassificationResult? classification = null,
        bool hasMedia = false)
    {
        TimestampUtc = timestampUtc;
        ProcessName = processName;
        PrivacyStatus = privacyStatus;
        CaptureSucceeded = captureSucceeded;
        OcrSucceeded = ocrSucceeded;
        HasText = hasText;
        Classification = classification;
        HasMedia = hasMedia;
    }

    /// <summary>
    /// Safe diagnostic string containing metadata only.
    /// Never outputs sensitive text, pixel counts, or window information.
    /// </summary>
    public override string ToString()
        => $"ActivityCaptureObservation [Timestamp={TimestampUtc:O}, Process={ProcessName ?? "None"}, Allowed={PrivacyStatus.IsAllowed}, Captured={CaptureSucceeded}, Ocr={OcrSucceeded}, HasText={HasText}]";
}
