using Dla.Agent.Activity.Model;
using Xunit;

namespace Dla.Agent.Tests;

public sealed class ActivityContractTests
{
    private readonly DateTimeOffset _start = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
    private readonly DateTimeOffset _end = new(2026, 11, 29, 10, 0, 15, TimeSpan.Zero);

    [Fact]
    public void Valid_period_constructs_and_serializes_cleanly()
    {
        var period = new ActivityPeriod(
            id: "act-a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            start: _start,
            end: _end,
            durationSeconds: 15.0,
            category: ActivityCategory.Education,
            evidenceState: EvidenceState.Strong,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals("chrome", false)
        );

        Assert.Equal("1", period.SchemaVersion);
        Assert.Equal("Education", period.Category.ToContractString());
        Assert.Equal("strong", period.EvidenceState.ToContractString());
        Assert.Equal("classified", period.Status.ToContractString());
        Assert.Equal("rules", period.Method.ToContractString());
        Assert.Equal("chrome", period.Signals.AppProcess);
        Assert.False(period.Signals.HasMedia);
        Assert.Equal(15.0, period.DurationSeconds);

        var json = period.ToJson();
        Assert.Contains("\"schema_version\":\"1\"", json);
        Assert.Contains("\"category\":\"Education\"", json);
        Assert.Contains("\"evidence_state\":\"strong\"", json);
        Assert.Contains("\"status\":\"classified\"", json);
        Assert.Contains("\"method\":\"rules\"", json);
        Assert.Contains("\"app_process\":\"chrome\"", json);
        Assert.Contains("\"has_media\":false", json);

        var ok = ActivityPeriod.TryParse(json, out var roundtrip, out var error);
        Assert.True(ok, error);
        Assert.NotNull(roundtrip);
        Assert.Equal(period.Id, roundtrip!.Id);
        Assert.Equal(period.Category, roundtrip.Category);
        Assert.Equal(period.DurationSeconds, roundtrip.DurationSeconds);
    }

    [Theory]
    [InlineData(ActivityCategory.Education, "Education")]
    [InlineData(ActivityCategory.WorkAndProductivity, "Work & Productivity")]
    [InlineData(ActivityCategory.Entertainment, "Entertainment")]
    [InlineData(ActivityCategory.SocialMedia, "Social Media")]
    [InlineData(ActivityCategory.NewsAndInformation, "News & Information")]
    [InlineData(ActivityCategory.Communication, "Communication")]
    [InlineData(ActivityCategory.Gaming, "Gaming")]
    [InlineData(ActivityCategory.Shopping, "Shopping")]
    [InlineData(ActivityCategory.OtherUnknown, "Other / Unknown")]
    public void All_nine_categories_serialize_and_parse_accurately(ActivityCategory cat, string expectedString)
    {
        Assert.Equal(expectedString, cat.ToContractString());
        Assert.True(ActivityCategoryExtensions.TryParseContract(expectedString, out var parsed));
        Assert.Equal(cat, parsed);
    }

    [Fact]
    public void Invalid_category_string_fails_parsing()
    {
        Assert.False(ActivityCategoryExtensions.TryParseContract("UnlistedCategory", out _));
        Assert.False(ActivityCategoryExtensions.TryParseContract("Study", out _)); // Legacy Contract 1/2 name, invalid in Contract 4
    }

    [Fact]
    public void Excluded_record_enforces_privacy_policy_a_invariants()
    {
        // 1. Factory method creates compliant excluded record
        var excluded = ActivityPeriod.CreateExcluded("act-11111111-2222-3333-4444-555555555555", _start, _end);
        Assert.Equal(ActivityCategory.OtherUnknown, excluded.Category);
        Assert.Equal(EvidenceState.Missing, excluded.EvidenceState);
        Assert.Equal(ActivityStatus.Excluded, excluded.Status);
        Assert.Null(excluded.Signals.AppProcess);
        Assert.False(excluded.Signals.HasMedia);

        // 2. Direct constructor throws if attempting to retain process name on excluded record
        var ex1 = Assert.Throws<ArgumentException>(() => new ActivityPeriod(
            id: "act-leak-1",
            start: _start,
            end: _end,
            durationSeconds: 15.0,
            category: ActivityCategory.OtherUnknown,
            evidenceState: EvidenceState.Missing,
            status: ActivityStatus.Excluded,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals("1password", false)
        ));
        Assert.Contains("Privacy Policy A violation", ex1.Message);

        // 3. Direct constructor throws if attempting to set category other than Other / Unknown
        var ex2 = Assert.Throws<ArgumentException>(() => new ActivityPeriod(
            id: "act-leak-2",
            start: _start,
            end: _end,
            durationSeconds: 15.0,
            category: ActivityCategory.WorkAndProductivity,
            evidenceState: EvidenceState.Missing,
            status: ActivityStatus.Excluded,
            method: ActivityMethod.Rules,
            signals: ActivitySignals.Empty
        ));
        Assert.Contains("Privacy Policy A violation", ex2.Message);

        // 4. Direct constructor throws if attempting to set has_media true on excluded record
        var ex3 = Assert.Throws<ArgumentException>(() => new ActivityPeriod(
            id: "act-leak-3",
            start: _start,
            end: _end,
            durationSeconds: 15.0,
            category: ActivityCategory.OtherUnknown,
            evidenceState: EvidenceState.Missing,
            status: ActivityStatus.Excluded,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals(null, true)
        ));
        Assert.Contains("Privacy Policy A violation", ex3.Message);
    }

    [Fact]
    public void Inconsistent_duration_and_timestamps_throw_argument_exception()
    {
        // Start to End is 15 seconds, but duration claims 30 seconds
        Assert.Throws<ArgumentException>(() => new ActivityPeriod(
            id: "act-bad-dur",
            start: _start,
            end: _end,
            durationSeconds: 30.0,
            category: ActivityCategory.Education,
            evidenceState: EvidenceState.Strong,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: ActivitySignals.Empty
        ));
    }

    [Fact]
    public void End_before_start_throws_argument_exception()
    {
        Assert.Throws<ArgumentException>(() => new ActivityPeriod(
            id: "act-bad-order",
            start: _end,
            end: _start,
            durationSeconds: 15.0,
            category: ActivityCategory.Education,
            evidenceState: EvidenceState.Strong,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: ActivitySignals.Empty
        ));
    }
}
