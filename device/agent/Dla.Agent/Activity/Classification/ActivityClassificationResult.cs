using Dla.Agent.Activity.Model;

namespace Dla.Agent.Activity.Classification;

/// <summary>
/// Safe, metadata-only output of classifying an observed foreground activity cycle.
/// Never retains OCR text, window titles, URLs, or pixel data.
/// </summary>
public sealed record ActivityClassificationResult(
    ActivityCategory Category,
    EvidenceState EvidenceState,
    ActivityStatus Status,
    ActivityMethod Method);
