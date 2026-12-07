using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace RadioDotNet.Search;

public sealed record PopularQuery(string Query, long Count);
public sealed record QueryStatistics(int Days, long Total, long UniqueQueries, long WithoutResults,
    PopularQuery[] Top);

public sealed partial class QueryStatisticsStore
{
    private readonly string path;
    private readonly TimeProvider clock;

    public QueryStatisticsStore(string path, TimeProvider? clock = null)
    {
        this.path = path;
        this.clock = clock ?? TimeProvider.System;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS search_events (
                update_id INTEGER PRIMARY KEY,
                occurred_at INTEGER NOT NULL,
                query TEXT NOT NULL,
                has_results INTEGER NOT NULL CHECK(has_results IN (0,1))
            );
            CREATE INDEX IF NOT EXISTS ix_search_events_time ON search_events(occurred_at);
            """;
        command.ExecuteNonQuery();
    }

    public void Record(long updateId, string query, bool hasResults)
    {
        var normalized = Whitespace().Replace(query.Trim().ToLowerInvariant().Replace('ё', 'е'), " ");
        if (normalized.Length is 0 or > 200) throw new ArgumentException("Invalid statistics query");
        using var db = Open();
        using var command = db.CreateCommand();
        // Telegram can replay the last update after a restart; do not count it twice.
        command.CommandText = """
            INSERT INTO search_events(update_id,occurred_at,query,has_results)
            VALUES ($id,$time,$query,$results) ON CONFLICT(update_id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$id", updateId);
        command.Parameters.AddWithValue("$time", clock.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$query", normalized);
        command.Parameters.AddWithValue("$results", hasResults ? 1 : 0);
        command.ExecuteNonQuery();
    }

    public QueryStatistics Report(int days)
    {
        if (days is < 1 or > 3650) throw new ArgumentOutOfRangeException(nameof(days));
        var now = clock.GetUtcNow();
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: true);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$from", now.AddDays(-days).ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", now.ToUnixTimeMilliseconds());
        command.CommandText = """
            SELECT count(*),count(DISTINCT query),coalesce(sum(1-has_results),0)
            FROM search_events WHERE occurred_at >= $from AND occurred_at <= $to
            """;
        long total, unique, withoutResults;
        using (var reader = command.ExecuteReader())
        {
            reader.Read();
            total = reader.GetInt64(0);
            unique = reader.GetInt64(1);
            withoutResults = reader.GetInt64(2);
        }
        command.CommandText = """
            SELECT query,count(*) AS frequency FROM search_events
            WHERE occurred_at >= $from AND occurred_at <= $to
            GROUP BY query ORDER BY frequency DESC,query COLLATE BINARY ASC LIMIT 10
            """;
        var top = new List<PopularQuery>();
        using (var reader = command.ExecuteReader())
            while (reader.Read()) top.Add(new PopularQuery(reader.GetString(0), reader.GetInt64(1)));
        transaction.Commit();
        return new QueryStatistics(days, total, unique, withoutResults, top.ToArray());
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
