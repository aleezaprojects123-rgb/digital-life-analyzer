using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dla.Agent.Activity.Model;

/// <summary>
/// An immutable recorded desktop activity period (Contract 4, schema_version 1).
/// </summary>
public sealed record ActivityPeriod
{
    public const string SchemaVersionValue = "1";

    public string SchemaVersion { get; }
    public string Id { get; }
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }
    public double DurationSeconds { get; }
    public ActivityCategory Category { get; }
    public EvidenceState EvidenceState { get; }
    public ActivityStatus Status { get; }
    public ActivityMethod Method { get; }
    public ActivitySignals Signals { get; }

    public ActivityPeriod(
        string id,
        DateTimeOffset start,
        DateTimeOffset end,
        double durationSeconds,
        ActivityCategory category,
        EvidenceState evidenceState,
        ActivityStatus status,
        ActivityMethod method,
        ActivitySignals signals,
        string schemaVersion = SchemaVersionValue)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Id must not be empty.", nameof(id));
        if (end < start)
            throw new ArgumentException($"End ({end:O}) must not be before start ({start:O}).", nameof(end));
        if (durationSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), durationSeconds, "Duration cannot be negative.");

        // Duration mathematical invariant: must equal end minus start (within 0.5s tolerance for rounding jitter)
        var actualDuration = (end - start).TotalSeconds;
        if (Math.Abs(actualDuration - durationSeconds) > 0.5)
            throw new ArgumentException($"Duration ({durationSeconds}s) is inconsistent with Start and End ({actualDuration}s).", nameof(durationSeconds));

        // Privacy Policy A Enforcement:
        if (status == ActivityStatus.Excluded)
        {
            if (category != ActivityCategory.OtherUnknown)
                throw new ArgumentException("Privacy Policy A violation: Excluded period must have category 'Other / Unknown'.", nameof(category));
            if (evidenceState != EvidenceState.Missing)
                throw new ArgumentException("Privacy Policy A violation: Excluded period must have evidence_state 'missing'.", nameof(evidenceState));
            if (signals.AppProcess is not null)
                throw new ArgumentException("Privacy Policy A violation: Excluded period must have null AppProcess.", nameof(signals));
            if (signals.HasMedia)
                throw new ArgumentException("Privacy Policy A violation: Excluded period must have HasMedia=false.", nameof(signals));
        }

        SchemaVersion = schemaVersion;
        Id = id;
        Start = start.ToUniversalTime();
        End = end.ToUniversalTime();
        DurationSeconds = durationSeconds;
        Category = category;
        EvidenceState = evidenceState;
        Status = status;
        Method = method;
        Signals = signals;
    }

    /// <summary>
    /// Factory for safely constructing a Privacy Policy A compliant excluded record.
    /// </summary>
    public static ActivityPeriod CreateExcluded(string id, DateTimeOffset start, DateTimeOffset end)
    {
        var duration = Math.Max(0.0, (end - start).TotalSeconds);
        return new ActivityPeriod(
            id: id,
            start: start,
            end: end,
            durationSeconds: duration,
            category: ActivityCategory.OtherUnknown,
            evidenceState: EvidenceState.Missing,
            status: ActivityStatus.Excluded,
            method: ActivityMethod.Rules,
            signals: ActivitySignals.Empty
        );
    }

    public string ToJson()
    {
        var obj = new JsonObject
        {
            ["schema_version"] = SchemaVersion,
            ["id"] = Id,
            ["start"] = Start.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["end"] = End.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["duration_seconds"] = DurationSeconds,
            ["category"] = Category.ToContractString(),
            ["evidence_state"] = EvidenceState.ToContractString(),
            ["status"] = Status.ToContractString(),
            ["method"] = Method.ToContractString(),
            ["signals"] = new JsonObject
            {
                ["app_process"] = Signals.AppProcess,
                ["has_media"] = Signals.HasMedia
            }
        };
        return obj.ToJsonString();
    }

    public static bool TryParse(string json, out ActivityPeriod? period, out string? error)
    {
        period = null;
        error = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("schema_version", out var svElem) || svElem.GetString() != SchemaVersionValue)
            {
                error = "Missing or invalid schema_version";
                return false;
            }

            if (!root.TryGetProperty("id", out var idElem) || string.IsNullOrWhiteSpace(idElem.GetString()))
            {
                error = "Missing id";
                return false;
            }
            var id = idElem.GetString()!;

            if (!root.TryGetProperty("start", out var startElem) || !DateTimeOffset.TryParse(startElem.GetString(), out var start))
            {
                error = "Invalid start timestamp";
                return false;
            }

            if (!root.TryGetProperty("end", out var endElem) || !DateTimeOffset.TryParse(endElem.GetString(), out var end))
            {
                error = "Invalid end timestamp";
                return false;
            }

            if (!root.TryGetProperty("duration_seconds", out var durElem) || !durElem.TryGetDouble(out var duration))
            {
                error = "Invalid duration_seconds";
                return false;
            }

            if (!root.TryGetProperty("category", out var catElem) || !ActivityCategoryExtensions.TryParseContract(catElem.GetString(), out var category))
            {
                error = "Invalid category";
                return false;
            }

            if (!root.TryGetProperty("evidence_state", out var evElem) || !EvidenceStateExtensions.TryParseContract(evElem.GetString(), out var evidence))
            {
                error = "Invalid evidence_state";
                return false;
            }

            if (!root.TryGetProperty("status", out var stElem) || !ActivityStatusExtensions.TryParseContract(stElem.GetString(), out var status))
            {
                error = "Invalid status";
                return false;
            }

            if (!root.TryGetProperty("method", out var methElem) || !ActivityMethodExtensions.TryParseContract(methElem.GetString(), out var method))
            {
                error = "Invalid method";
                return false;
            }

            string? appProcess = null;
            bool hasMedia = false;
            if (root.TryGetProperty("signals", out var sigElem) && sigElem.ValueKind == JsonValueKind.Object)
            {
                if (sigElem.TryGetProperty("app_process", out var appElem) && appElem.ValueKind == JsonValueKind.String)
                    appProcess = appElem.GetString();
                if (sigElem.TryGetProperty("has_media", out var medElem) && (medElem.ValueKind == JsonValueKind.True || medElem.ValueKind == JsonValueKind.False))
                    hasMedia = medElem.GetBoolean();
            }

            period = new ActivityPeriod(id, start, end, duration, category, evidence, status, method, new ActivitySignals(appProcess, hasMedia));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
