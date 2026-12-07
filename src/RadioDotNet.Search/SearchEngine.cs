using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace RadioDotNet.Search;

public sealed class SearchEngine(string path)
{
    private sealed record Candidate(int Number, string Kind, double? Start, double? End,
        string Subject, string[] Links, Segment[] Segments, string Original, double Rank);

    public SearchResult Search(string query, int limit = 10)
    {
        query = query.Trim();
        if (query.Length > 200) throw new ArgumentException("Запрос должен быть не длиннее 200 символов");
        var words = TextNormalizer.Tokens(query).Distinct().ToArray();
        if (words.Length == 0) throw new ArgumentException("Введите слово или название технологии");
        if (words.Length > 20) throw new ArgumentException("В запросе должно быть не больше 20 слов");
        if (limit is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(limit));
        using var db = SearchIndex.Open(path);
        var candidates = Candidates(db, words, false);
        var strictEpisodes = candidates.Select(r => r.Number).ToHashSet();
        var expanded = false;
        if (strictEpisodes.Count < Math.Min(5, limit) && words.Length > 1)
        {
            var extra = Candidates(db, words, true).Where(r => !strictEpisodes.Contains(r.Number)).ToArray();
            expanded = extra.Length > 0;
            candidates.AddRange(extra);
        }
        var phrase = TextNormalizer.Normalize(query);
        var queryWords = words.ToHashSet();
        var hits = new List<SearchHit>();
        foreach (var group in candidates.GroupBy(c => c.Number))
        {
            var moments = new List<Moment>();
            foreach (var row in group)
            {
                var start = row.Start;
                var end = row.End;
                var excerpt = row.Original;
                var searchable = row.Kind == "transcript" ? row.Original
                    : row.Subject + " " + row.Original + " " + string.Join(' ', row.Links);
                if (row.Segments.Length > 0)
                {
                    var best = Enumerable.Range(0, row.Segments.Length).OrderByDescending(i =>
                        TextNormalizer.Tokens(row.Segments[i].Text).Distinct().Count(queryWords.Contains))
                        .ThenByDescending(i => TextNormalizer.Normalize(row.Segments[i].Text).Contains(phrase, StringComparison.Ordinal))
                        .ThenBy(i => i).First();
                    start = row.Segments[best].Start;
                    end = row.Segments[best].End;
                    // Put the matching utterance first; neighboring context follows.
                    excerpt = string.Join(' ', row.Segments.Skip(best).Take(2).Select(s => s.Text));
                }
                var score = -row.Rank + (TextNormalizer.Normalize(searchable).Contains(phrase, StringComparison.Ordinal) ? 1 : 0)
                    + (row.Kind == "topic" ? 0.3 : 0);
                moments.Add(new Moment(start, end, row.Subject, row.Links, excerpt,
                    row.Kind != "transcript", score));
            }
            // When a matching topic has a matching spoken passage, prefer the spoken time.
            moments = moments.Select(m => !m.MetadataOnly && m.Subject.Length > 0
                ? m with
                {
                    Score = Math.Max(m.Score, moments.Where(t => t.MetadataOnly && t.Subject == m.Subject)
                    .Select(t => t.Score + 0.1).DefaultIfEmpty(0).Max())
                } : m).ToList();
            var selected = new List<Moment>();
            foreach (var moment in moments.OrderByDescending(m => m.Score))
            {
                if (selected.Any(m => Duplicate(moment, m))) continue;
                selected.Add(moment);
                if (selected.Count == 2) break;
            }
            using var getEpisode = db.CreateCommand();
            getEpisode.CommandText = "SELECT data FROM episodes WHERE number=$number";
            getEpisode.Parameters.AddWithValue("$number", group.Key);
            var ep = JsonSerializer.Deserialize<Episode>((string)getEpisode.ExecuteScalar()!)!;
            var partial = !strictEpisodes.Contains(ep.Number);
            hits.Add(new SearchHit(ep.Number, ep.Title, ep.Date, ep.Home, ep.Video,
                selected.ToArray(), moments.Max(m => m.Score), partial));
        }
        return new SearchResult(query, hits.OrderBy(h => h.PartialMatch)
            .ThenByDescending(h => h.Score).ThenByDescending(h => h.Number).Take(limit).ToArray(), expanded);
    }

    private static bool Duplicate(Moment a, Moment b) =>
        (a.Start is null && b.Start is null)
        || (a.Start is not null && b.Start is not null && Math.Abs(a.Start.Value - b.Start.Value) < 40)
        || (a.Subject.Length > 0 && a.Subject == b.Subject && (a.MetadataOnly || b.MetadataOnly));

    private static List<Candidate> Candidates(SqliteConnection db, string[] words, bool broad)
    {
        using var command = db.CreateCommand();
        // Apply the cap per episode before the global sort, to preserve diverse results.
        command.CommandText = """
            WITH matched AS MATERIALIZED (
                SELECT d.*,bm25(search,1.0,3.0,4.0,1.5) AS relevance
                FROM search JOIN documents d ON d.id=search.rowid WHERE search MATCH $query
            ), numbered AS (
                SELECT *,row_number() OVER (
                    PARTITION BY number ORDER BY relevance,id
                ) AS position FROM matched
            ) SELECT * FROM numbered WHERE position<=12 ORDER BY relevance,number DESC
            """;
        command.Parameters.AddWithValue("$query", TextNormalizer.MatchExpression(words, broad));
        using var reader = command.ExecuteReader();
        var rows = new List<Candidate>();
        while (reader.Read())
            rows.Add(new Candidate(reader.GetInt32(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetDouble(3), reader.IsDBNull(4) ? null : reader.GetDouble(4),
                reader.GetString(5), JsonSerializer.Deserialize<string[]>(reader.GetString(6))!,
                JsonSerializer.Deserialize<Segment[]>(reader.GetString(7))!, reader.GetString(8), reader.GetDouble(9)));
        return rows;
    }
}
