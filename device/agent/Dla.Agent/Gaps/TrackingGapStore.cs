using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Dla.Agent.Gaps;

/// <summary>Why tracking was off. The words are used in the reports, so they are part of contracts/tracking-gap.schema.json.</summary>
public static class GapReason
{
    public const string Stopped = "stopped";                    // website recording stopped with an emailed code
    public const string ExtensionSilent = "extension_silent";   // the browser is open but the extension is not answering
    public const string Paused = "paused";                      // paused from the tray
    public const string AppQuit = "app_quit";                   // Quit from the tray
    public const string AppStopped = "app_stopped";             // the program ended without saying goodbye
}

/// <summary>One stretch of time in which tracking was off. End is null while it is still off. It holds no activity at all.</summary>
public sealed record TrackingGap(DateTimeOffset Start, DateTimeOffset? End, string Reason, string? Browser);

/// <summary>
/// The "tracking was off from X to Y" records, in their own table of the local database (dla.db), kept 30 days like everything
/// else and never sent anywhere. The table is added next to the event tables without raising the database's schema version,
/// so an older copy of the program can still open the file.
///
/// At most one gap is open for one reason and browser at a time.
/// </summary>
public sealed class TrackingGapStore : IDisposable
{
    public const int RetentionDays = 30;

    private readonly object _lock = new();
    private readonly SqliteConnection _db;
    private bool _disposed;

    private TrackingGapStore(SqliteConnection db) => _db = db;

    public static TrackingGapStore Open(string databasePath)
    {
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        try
        {
            db.Open();
            var store = new TrackingGapStore(db);
            store.Run("PRAGMA busy_timeout=5000;");
            store.Run("CREATE TABLE IF NOT EXISTS tracking_gaps (reason TEXT NOT NULL, browser TEXT NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER);");
            store.Run("CREATE INDEX IF NOT EXISTS idx_tracking_gaps_start ON tracking_gaps (start_ms);");
            store.Run("CREATE TABLE IF NOT EXISTS tracking_marks (key TEXT NOT NULL PRIMARY KEY, value TEXT NOT NULL);");
            return store;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <summary>Starts a gap, unless one is already open for this reason and browser.</summary>
    public void Begin(string reason, string browser, DateTimeOffset at)
    {
        lock (_lock)
        {
            if (_disposed) return;
            Run("INSERT INTO tracking_gaps (reason, browser, start_ms) SELECT $r, $b, $at " +
                "WHERE NOT EXISTS (SELECT 1 FROM tracking_gaps WHERE reason = $r AND browser = $b AND end_ms IS NULL);",
                ("$r", reason), ("$b", browser), ("$at", at.ToUnixTimeMilliseconds()));
        }
    }

    /// <summary>Ends the open gap for this reason and browser, if there is one. A gap of no length is removed.</summary>
    public void End(string reason, string browser, DateTimeOffset at)
    {
        lock (_lock)
        {
            if (_disposed) return;
            var ms = at.ToUnixTimeMilliseconds();
            Run("DELETE FROM tracking_gaps WHERE reason = $r AND browser = $b AND end_ms IS NULL AND start_ms >= $at;", ("$r", reason), ("$b", browser), ("$at", ms));
            Run("UPDATE tracking_gaps SET end_ms = $at WHERE reason = $r AND browser = $b AND end_ms IS NULL;", ("$r", reason), ("$b", browser), ("$at", ms));
        }
    }

    /// <summary>Ends every open gap, except those of one reason if given.</summary>
    public void EndAll(DateTimeOffset at, string? except = null)
    {
        lock (_lock)
        {
            if (_disposed) return;
            var ms = at.ToUnixTimeMilliseconds();
            var keep = except ?? "";
            Run("DELETE FROM tracking_gaps WHERE end_ms IS NULL AND reason <> $keep AND start_ms >= $at;", ("$keep", keep), ("$at", ms));
            Run("UPDATE tracking_gaps SET end_ms = $at WHERE end_ms IS NULL AND reason <> $keep;", ("$keep", keep), ("$at", ms));
        }
    }

    /// <summary>A gap whose start and end are both already known.</summary>
    public void Add(string reason, string browser, DateTimeOffset start, DateTimeOffset end)
    {
        lock (_lock)
        {
            if (_disposed || end <= start) return;
            Run("INSERT INTO tracking_gaps (reason, browser, start_ms, end_ms) VALUES ($r, $b, $s, $e);",
                ("$r", reason), ("$b", browser), ("$s", start.ToUnixTimeMilliseconds()), ("$e", end.ToUnixTimeMilliseconds()));
        }
    }

    /// <summary>The gaps that overlap [from, to), oldest first. Times are not cut to the range.</summary>
    public IReadOnlyList<TrackingGap> Read(DateTimeOffset from, DateTimeOffset to)
    {
        lock (_lock)
        {
            var list = new List<TrackingGap>();
            if (_disposed) return list;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT start_ms, end_ms, reason, browser FROM tracking_gaps " +
                              "WHERE start_ms < $to AND (end_ms IS NULL OR end_ms > $from) ORDER BY start_ms, reason;";
            cmd.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var browser = reader.GetString(3);
                list.Add(new TrackingGap(
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)),
                    reader.IsDBNull(1) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                    reader.GetString(2),
                    browser.Length == 0 ? null : browser));
            }
            return list;
        }
    }

    public string? Mark(string key)
    {
        lock (_lock)
        {
            if (_disposed) return null;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT value FROM tracking_marks WHERE key = $k;";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetMark(string key, string value)
    {
        lock (_lock)
        {
            if (_disposed) return;
            Run("INSERT INTO tracking_marks (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value;", ("$k", key), ("$v", value));
        }
    }

    public DateTimeOffset? Time(string key) =>
        long.TryParse(Mark(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    public void SetTime(string key, DateTimeOffset value) => SetMark(key, value.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

    /// <summary>Deletes gaps that ended more than 30 days ago. Nothing happens when the PC's clock is obviously wrong.</summary>
    public void Prune(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_disposed || now < new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)) return;
            Run("DELETE FROM tracking_gaps WHERE end_ms IS NOT NULL AND end_ms < $cutoff;", ("$cutoff", now.AddDays(-RetentionDays).ToUnixTimeMilliseconds()));
        }
    }

    private void Run(string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _db.Dispose();
        }
    }
}
