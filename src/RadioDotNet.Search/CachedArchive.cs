using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace RadioDotNet.Search;

public static partial class CachedArchive
{
    public static Episode[] Load(string directory)
    {
        // Read provenance only: the stored index may use an older normalization version.
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "index.sqlite3"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT value FROM metadata WHERE key='sources'";
        var manifest = JsonSerializer.Deserialize<Dictionary<string, Dictionary<int, string>>>(
            (string?)command.ExecuteScalar() ?? throw new InvalidDataException("Missing source manifest"))!;
        if (!manifest.ContainsKey("metadata") || !manifest.ContainsKey("transcript"))
            throw new InvalidDataException("Missing cached source lists; run update first");

        string? Read(string kind, int number)
        {
            if (!manifest[kind].TryGetValue(number, out var hash)) return null;
            if (!Hash().IsMatch(hash)) throw new InvalidDataException("Invalid cached source hash");
            return File.ReadAllText(Path.Combine(directory, "cache", hash));
        }
        return manifest.Values.SelectMany(m => m.Keys).Distinct().Order()
            .Select(n => EpisodeParser.Parse(n, Read("metadata", n), Read("transcript", n))).ToArray();
    }

    [GeneratedRegex(@"^[a-f0-9]{40}$")]
    private static partial Regex Hash();
}
