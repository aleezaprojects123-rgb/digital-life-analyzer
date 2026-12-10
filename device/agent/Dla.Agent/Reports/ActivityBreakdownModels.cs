namespace Dla.Agent.Reports;

/// <summary>Total categorized desktop activity time and period count for one Contract 4 category.</summary>
public sealed record ActivityCategorySummary(string Category, double Seconds, int PeriodCount);

/// <summary>Sanitized activity period record exposed to the local UI (never holds raw OCR text, titles, or URLs).</summary>
public sealed record ActivityPeriodSummaryItem(
    string Id,
    DateTimeOffset Start,
    DateTimeOffset End,
    double DurationSeconds,
    string Category,
    string EvidenceState,
    string Status,
    string Method,
    string? AppProcess,
    bool HasMedia);

/// <summary>
/// Categorized desktop activity summary for a report period.
/// Kept completely separate from website visit totals, platform cards, and quick visits.
/// </summary>
public sealed record ActivityBreakdown(
    double TotalSeconds,
    int PeriodCount,
    int ExcludedCount,
    double ExcludedSeconds,
    IReadOnlyList<ActivityCategorySummary> Categories,
    IReadOnlyList<ActivityPeriodSummaryItem> Periods);
