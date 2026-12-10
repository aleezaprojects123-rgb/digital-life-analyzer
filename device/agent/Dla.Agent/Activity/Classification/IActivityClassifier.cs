using Dla.Agent.Activity.Ocr;

namespace Dla.Agent.Activity.Classification;

/// <summary>
/// Categorizes a foreground desktop observation into one of the nine Contract 4 categories
/// using sanitized process identity, transient in-memory OCR text, and active media state.
/// Implementations must never persist, log, or return raw OCR text.
/// </summary>
public interface IActivityClassifier
{
    ActivityClassificationResult Classify(string? processName, OcrResult? ocrResult, bool hasMedia);
}
