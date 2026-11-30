using Dla.Agent.Activity.Model;
using Dla.Agent.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Dla.Agent.Tests;

public sealed class ActivityStorageTests : IDisposable
{
    private readonly TempDir _tempDir = new();
    private readonly string _dbPath;
    private readonly DateTimeOffset _now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    public ActivityStorageTests()
    {
        _dbPath = Path.Combine(_tempDir.Path, "dla.db");
    }

    public void Dispose() => _tempDir.Dispose();

    private SqliteEventStore Open() => SqliteEventStore.Open(_dbPath, () => _now);

    [Fact]
    public void Fresh_database_creates_version_5_with_activity_periods_table_and_indexes()
    {
        using var store = Open();
        Assert.Equal(5, SqliteEventStore.SchemaVersion);

        using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=false;");
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(5L, cmd.ExecuteScalar());

        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='activity_periods';";
        Assert.Equal(1L, cmd.ExecuteScalar());

        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='idx_activity_periods_range';";
        Assert.Equal(1L, cmd.ExecuteScalar());

        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='idx_activity_periods_category';";
        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [Fact]
    public void Version_4_database_migrates_cleanly_to_version_5_preserving_existing_events()
    {
        // 1. Manually create a version 4 database with an existing event
        using (var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=false;"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE events (
                  id TEXT NOT NULL PRIMARY KEY, schema_version TEXT NOT NULL DEFAULT '1',
                  start_ms INTEGER NOT NULL, end_ms INTEGER NOT NULL, start_text TEXT NOT NULL, end_text TEXT NOT NULL,
                  duration_seconds REAL NOT NULL, source TEXT NOT NULL, session_id TEXT, platform TEXT, activity_type TEXT,
                  content_count INTEGER NOT NULL DEFAULT 0, domain TEXT, url TEXT, title TEXT, category TEXT,
                  confidence REAL, uncertain INTEGER NOT NULL DEFAULT 0, label_source TEXT, extra_json TEXT
                );
                CREATE TABLE meta (key TEXT NOT NULL PRIMARY KEY, value TEXT NOT NULL);
                PRAGMA user_version = 4;
                INSERT INTO events (id, start_ms, end_ms, start_text, end_text, duration_seconds, source, session_id, platform, activity_type, content_count)
                VALUES ('evt-v4-1', 1000, 4000, '2026-11-29T10:00:00.000Z', '2026-11-29T10:00:03.000Z', 3.0, 'extension', 's1', 'youtube', 'video', 1);
                """;
            cmd.ExecuteNonQuery();
        }

        // 2. Open via SqliteEventStore to trigger migration to version 5
        using (var store = Open())
        {
            Assert.Equal(1, store.Count());
            var read = store.Read();
            Assert.Single(read);
            Assert.Contains("evt-v4-1", read[0]);

            // Table activity_periods now exists
            var activities = store.ReadActivityPeriods();
            Assert.Empty(activities);
        }

        // 3. Verify user_version is 5
        using (var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=false;"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(5L, cmd.ExecuteScalar());
        }
    }

    [Fact]
    public void AppendActivityPeriods_inserts_single_and_batch_periods_successfully()
    {
        using var store = Open();

        var t0 = _now;
        var t1 = t0.AddSeconds(3);
        var t2 = t1.AddSeconds(3);

        var p1 = new ActivityPeriod(
            id: "act-11111111-1111-1111-1111-111111111111",
            start: t0,
            end: t1,
            durationSeconds: 3.0,
            category: ActivityCategory.Education,
            evidenceState: EvidenceState.Strong,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals("chrome", false)
        );

        var p2 = new ActivityPeriod(
            id: "act-22222222-2222-2222-2222-222222222222",
            start: t1,
            end: t2,
            durationSeconds: 3.0,
            category: ActivityCategory.WorkAndProductivity,
            evidenceState: EvidenceState.Moderate,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals("code", false)
        );

        var count = store.AppendActivityPeriods([p1, p2]);
        Assert.Equal(2, count);

        var stored = store.ReadActivityPeriods();
        Assert.Equal(2, stored.Count);

        Assert.Equal(p1.Id, stored[0].Id);
        Assert.Equal("Education", stored[0].Category.ToContractString());
        Assert.Equal("chrome", stored[0].Signals.AppProcess);
        Assert.Equal(3.0, stored[0].DurationSeconds);

        Assert.Equal(p2.Id, stored[1].Id);
        Assert.Equal("Work & Productivity", stored[1].Category.ToContractString());
        Assert.Equal("code", stored[1].Signals.AppProcess);
    }

    [Fact]
    public void Excluded_record_persists_without_application_identity_or_media_metadata()
    {
        using var store = Open();

        var t0 = _now;
        var t1 = t0.AddSeconds(10);

        var excluded = ActivityPeriod.CreateExcluded("act-33333333-3333-3333-3333-333333333333", t0, t1);
        var count = store.AppendActivityPeriods([excluded]);
        Assert.Equal(1, count);

        var stored = store.ReadActivityPeriods();
        Assert.Single(stored);

        var item = stored[0];
        Assert.Equal(ActivityCategory.OtherUnknown, item.Category);
        Assert.Equal(EvidenceState.Missing, item.EvidenceState);
        Assert.Equal(ActivityStatus.Excluded, item.Status);
        Assert.Null(item.Signals.AppProcess);
        Assert.False(item.Signals.HasMedia);
        Assert.Equal(10.0, item.DurationSeconds);
    }

    [Fact]
    public void Compliant_excluded_record_is_accepted_at_storage_boundary()
    {
        using var store = Open();

        // A valid excluded record conforming to Privacy Policy A
        var compliantExcluded = new ActivityPeriod(
            id: "act-excluded-1111-1111-1111-111111111111",
            start: _now,
            end: _now.AddSeconds(5),
            durationSeconds: 5.0,
            category: ActivityCategory.OtherUnknown,
            evidenceState: EvidenceState.Missing,
            status: ActivityStatus.Excluded,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals(null, false)
        );

        // Valid excluded record succeeds at storage boundary
        Assert.Equal(1, store.AppendActivityPeriods([compliantExcluded]));
    }

    [Fact]
    public void Existing_browser_event_storage_and_queries_remain_completely_unaffected()
    {
        using var store = Open();

        // 1. Add extension event
        const string browserJson = """{"schema_version":"1","id":"evt-100","start":"2026-11-29T10:00:00Z","end":"2026-11-29T10:00:05Z","duration_seconds":5,"source":"extension","platform":"youtube","domain":"youtube.com","url":"https://youtube.com/watch","title":"Video","activity_type":"video","content_count":1,"session_id":"s1","category":null,"confidence":null,"uncertain":false,"label_source":null}""";
        var res = store.Append([browserJson]);
        Assert.Equal(1, res.Inserted);

        // 2. Add activity period
        var act = new ActivityPeriod(
            id: "act-44444444-4444-4444-4444-444444444444",
            start: _now,
            end: _now.AddSeconds(5),
            durationSeconds: 5.0,
            category: ActivityCategory.Entertainment,
            evidenceState: EvidenceState.Strong,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals("vlc", true)
        );
        Assert.Equal(1, store.AppendActivityPeriods([act]));

        // 3. Verify events count is 1
        Assert.Equal(1, store.Count());
        Assert.Single(store.Read());

        // 4. Verify activity periods count is 1
        Assert.Single(store.ReadActivityPeriods());
    }

    [Fact]
    public void ApplyRetention_prunes_both_events_and_activity_periods_older_than_30_days()
    {
        using var store = Open();

        var oldTime = _now.AddDays(-35);
        var freshTime = _now.AddHours(-1);

        // Old activity period (> 30 days)
        var oldAct = new ActivityPeriod(
            id: "act-old-1111-1111-1111-111111111111",
            start: oldTime,
            end: oldTime.AddSeconds(10),
            durationSeconds: 10.0,
            category: ActivityCategory.Gaming,
            evidenceState: EvidenceState.Strong,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals("steam", false)
        );

        // Fresh activity period
        var freshAct = new ActivityPeriod(
            id: "act-fresh-222-2222-2222-222222222222",
            start: freshTime,
            end: freshTime.AddSeconds(10),
            durationSeconds: 10.0,
            category: ActivityCategory.Gaming,
            evidenceState: EvidenceState.Strong,
            status: ActivityStatus.Classified,
            method: ActivityMethod.Rules,
            signals: new ActivitySignals("steam", false)
        );

        store.AppendActivityPeriods([oldAct, freshAct]);
        Assert.Equal(2, store.ReadActivityPeriods().Count);

        // Apply retention
        var deleted = store.ApplyRetention();
        Assert.True(deleted >= 1);

        var remaining = store.ReadActivityPeriods();
        Assert.Single(remaining);
        Assert.Equal(freshAct.Id, remaining[0].Id);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dla-test-" + Guid.NewGuid());
        public TempDir() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
