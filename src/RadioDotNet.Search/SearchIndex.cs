using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace RadioDotNet.Search;

public static class SearchIndex
{
    public const string SchemaVersion = "3";

    public static IEnumerable<(Segment[] Segments, Topic? Topic)> Windows(Episode episode)
    {
        var segments = episode.Segments;
        var i = 0;
        while (i < segments.Length)
        {
            var first = segments[i];
            var topic = EpisodeParser.TopicAt(episode.Topics, first.Start);
            var j = i;
            while (j < segments.Length)
            {
                var current = segments[j];
                if (EpisodeParser.TopicAt(episode.Topics, current.Start) != topic) break;
                if (j > i && (current.Start - first.Start >= 45 || current.Start - segments[j - 1].End > 20))
                    break;
                j++;
            }
            yield return (segments[i..j], topic);
            var next = i + 1;
            while (next < j && segments[next].Start - first.Start < 30) next++;
            i = next;
        }
    }

    public static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM metadata WHERE key='schema_version'";
            if (command.ExecuteScalar() as string != SchemaVersion)
                throw new InvalidDataException("Index schema changed; run update --force");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static string? Sources(string path)
    {
        using var db = Open(path);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT value FROM metadata WHERE key='sources'";
        return command.ExecuteScalar() as string;
    }

    public static void Build(IReadOnlyList<Episode> episodes, string path, string sources = "{}")
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"index-{Guid.NewGuid():N}.sqlite3");
        try
        {
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = temporary,
                Pooling = false
            }.ToString()))
            {
                db.Open();
                using (var schema = db.CreateCommand())
                {
                    schema.CommandText = """
                        CREATE TABLE metadata (key TEXT PRIMARY KEY,value TEXT NOT NULL);
                        CREATE TABLE episodes (number INTEGER PRIMARY KEY,data TEXT NOT NULL);
                        CREATE TABLE documents (
                            id INTEGER PRIMARY KEY,number INTEGER,kind TEXT,start REAL,end REAL,
                            subject TEXT,links TEXT,segments TEXT,original TEXT
                        );
                        CREATE VIRTUAL TABLE search USING fts5(body,title,subject,links);
                        """;
                    schema.ExecuteNonQuery();
                }
                using var transaction = db.BeginTransaction();
                using var insertDoc = db.CreateCommand();
                insertDoc.Transaction = transaction;
                insertDoc.CommandText = """
                    INSERT INTO documents VALUES (NULL,$number,$kind,$start,$end,$subject,$links,$segments,$original);
                    SELECT last_insert_rowid();
                    """;
                foreach (var name in new[] { "number", "kind", "start", "end", "subject", "links", "segments", "original" })
                    insertDoc.Parameters.Add(new SqliteParameter("$" + name, DBNull.Value));
                using var insertFts = db.CreateCommand();
                insertFts.Transaction = transaction;
                insertFts.CommandText = "INSERT INTO search(rowid,body,title,subject,links) VALUES ($id,$body,$title,$subject,$links)";
                foreach (var name in new[] { "id", "body", "title", "subject", "links" })
                    insertFts.Parameters.Add(new SqliteParameter("$" + name, DBNull.Value));

                void Document(Episode ep, string kind, double? start, double? end, string subject,
                    string[] links, Segment[] segments, string original, params string[] fields)
                {
                    object[] values = [ep.Number, kind, (object?)start ?? DBNull.Value,
                        (object?)end ?? DBNull.Value, subject, JsonSerializer.Serialize(links),
                        JsonSerializer.Serialize(segments), original];
                    for (var p = 0; p < values.Length; p++) insertDoc.Parameters[p].Value = values[p];
                    var id = (long)insertDoc.ExecuteScalar()!;
                    insertFts.Parameters[0].Value = id;
                    for (var p = 0; p < fields.Length; p++)
                        insertFts.Parameters[p + 1].Value = TextNormalizer.Normalize(fields[p]);
                    insertFts.ExecuteNonQuery();
                }

                foreach (var ep in episodes)
                {
                    using var insertEp = db.CreateCommand();
                    insertEp.Transaction = transaction;
                    insertEp.CommandText = "INSERT INTO episodes VALUES ($number,$data)";
                    insertEp.Parameters.AddWithValue("$number", ep.Number);
                    insertEp.Parameters.AddWithValue("$data", JsonSerializer.Serialize(ep with { Segments = [] }));
                    insertEp.ExecuteNonQuery();
                    Document(ep, "episode", null, null, "", [], [], ep.Title + "\n" + ep.Description,
                        ep.Description, ep.Title, "", "");
                    foreach (var topic in ep.Topics)
                        Document(ep, "topic", topic.Start, topic.Start, topic.Subject, topic.Links, [], "",
                            "", "", topic.Subject, string.Join(' ', topic.Links));
                    foreach (var (group, topic) in Windows(ep))
                    {
                        var body = string.Join(' ', group.Select(s => s.Text));
                        Document(ep, "transcript", group[0].Start, group[^1].End,
                            topic?.Subject ?? "", topic?.Links ?? [], group, body, body, "", "", "");
                    }
                }
                foreach (var (key, value) in new Dictionary<string, string>
                {
                    ["schema_version"] = SchemaVersion,
                    ["updated_at"] = DateTimeOffset.UtcNow.ToString("O"),
                    ["sources"] = sources
                })
                {
                    using var metadata = db.CreateCommand();
                    metadata.Transaction = transaction;
                    metadata.CommandText = "INSERT INTO metadata VALUES ($key,$value)";
                    metadata.Parameters.AddWithValue("$key", key);
                    metadata.Parameters.AddWithValue("$value", value);
                    metadata.ExecuteNonQuery();
                }
                using var optimize = db.CreateCommand();
                optimize.Transaction = transaction;
                optimize.CommandText = "INSERT INTO search(search) VALUES ('optimize')";
                optimize.ExecuteNonQuery();
                transaction.Commit();
                using var check = db.CreateCommand();
                check.CommandText = "PRAGMA quick_check";
                if (check.ExecuteScalar() as string != "ok") throw new InvalidDataException("Index integrity check failed");
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
