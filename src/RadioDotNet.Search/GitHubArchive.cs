using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace RadioDotNet.Search;

public sealed partial class GitHubArchive(HttpClient http, ILogger<GitHubArchive> logger)
{
    private sealed record SourceFile(string Sha, string Url);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly (string Kind, string Repo, Regex Pattern)[] Sources =
    [
        ("metadata", "DotNetRu/Audit", MetadataPath()),
        ("transcript", "DotNetRu/Site", TranscriptPath())
    ];

    public async Task<UpdateSummary> Update(string dataDirectory, bool force, CancellationToken ct)
    {
        Directory.CreateDirectory(dataDirectory);
        // Cross-process exclusion: a manual update cannot race the background updater.
        await using var updateLock = new FileStream(Path.Combine(dataDirectory, "update.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var tasks = Sources.Select(async source =>
            (source.Kind, Files: await ListFiles(source.Repo, source.Pattern, ct))).ToArray();
        var listings = await Task.WhenAll(tasks);
        var found = listings.ToDictionary(s => s.Kind, s => s.Files);
        var manifest = JsonSerializer.Serialize(new SortedDictionary<string, SortedDictionary<int, string>>(
            found.ToDictionary(kv => kv.Key,
                kv => new SortedDictionary<int, string>(kv.Value.ToDictionary(x => x.Key, x => x.Value.Sha)))));
        var path = Path.Combine(dataDirectory, "index.sqlite3");
        if (!force && File.Exists(path))
        {
            try
            {
                if (SearchIndex.Sources(path) == manifest)
                {
                    logger.LogInformation("Sources unchanged; keeping current index");
                    return new UpdateSummary(false);
                }
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException)
            {
                logger.LogWarning("Existing index needs rebuilding");
            }
        }
        var cache = Path.Combine(dataDirectory, "cache");
        Directory.CreateDirectory(cache);
        var files = found.Values.SelectMany(v => v.Values).DistinctBy(f => f.Sha).ToArray();
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (file, token) =>
            {
                var target = Path.Combine(cache, file.Sha);
                if (File.Exists(target)) return;
                var content = await Fetch(file.Url, token);
                _ = Utf8.GetString(content);
                VerifyBlob(content, file.Sha);
                var temporary = target + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    await File.WriteAllBytesAsync(temporary, content, token);
                    File.Move(temporary, target, true);
                }
                finally { File.Delete(temporary); }
            });

        string? Read(string kind, int number) => found[kind].TryGetValue(number, out var file)
            ? Utf8.GetString(File.ReadAllBytes(Path.Combine(cache, file.Sha))) : null;
        var numbers = found.Values.SelectMany(f => f.Keys).Distinct().Order().ToArray();
        var episodes = numbers.Select(n =>
        {
            ct.ThrowIfCancellationRequested();
            return EpisodeParser.Parse(n, Read("metadata", n), Read("transcript", n));
        }).ToArray();
        ct.ThrowIfCancellationRequested();
        SearchIndex.Build(episodes, path, manifest);
        var summary = new UpdateSummary(true, episodes.Length, found["transcript"].Count,
            found["metadata"].Count, episodes.Sum(ep => ep.Segments.Length),
            found["transcript"].Keys.Except(found["metadata"].Keys).Order().ToArray(),
            found["metadata"].Keys.Except(found["transcript"].Keys).Order().ToArray());
        logger.LogInformation("Index published: {Episodes} episodes, {Segments} utterances, {Descriptions} descriptions",
            summary.Episodes, summary.Segments, summary.Descriptions);
        return summary;
    }

    private async Task<Dictionary<int, SourceFile>> ListFiles(string repo, Regex pattern, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(await Fetch(
            $"https://api.github.com/repos/{repo}/git/trees/master?recursive=1", ct));
        var root = document.RootElement;
        if (root.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean())
            throw new InvalidDataException($"Incomplete GitHub tree for {repo}");
        var tree = root.GetProperty("sha").GetString()!;
        var files = new Dictionary<int, SourceFile>();
        foreach (var item in root.GetProperty("tree").EnumerateArray())
        {
            var path = item.GetProperty("path").GetString()!;
            var match = pattern.Match(path);
            if (!match.Success || item.GetProperty("type").GetString() != "blob") continue;
            var sha = item.GetProperty("sha").GetString()!;
            if (!Hash().IsMatch(sha)) throw new InvalidDataException("Invalid GitHub object hash");
            files.Add(int.Parse(match.Groups[1].Value),
                new SourceFile(sha, $"https://raw.githubusercontent.com/{repo}/{tree}/{path}"));
        }
        if (files.Count == 0) throw new InvalidDataException($"No matching files in {repo}");
        return files;
    }

    private async Task<byte[]> Fetch(string url, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("radiodotnet-search/1.0");
                if (request.RequestUri!.Host == "api.github.com")
                {
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    if (Environment.GetEnvironmentVariable("GITHUB_TOKEN") is { Length: > 0 } token)
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }
                using var response = await http.SendAsync(request, ct);
                if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
                    throw new HttpRequestException("Transient GitHub response", null, response.StatusCode);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsByteArrayAsync(ct);
            }
            catch (HttpRequestException ex) when (attempt < 2 &&
                (ex.StatusCode is null || (int)ex.StatusCode >= 500 || ex.StatusCode == HttpStatusCode.TooManyRequests))
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested && attempt < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
            }
        }
    }

    public static void VerifyBlob(byte[] content, string expected)
    {
        // Git object IDs cover both the blob header and content.
        var header = Encoding.ASCII.GetBytes($"blob {content.Length}\0");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(header);
        hash.AppendData(content);
        if (!Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(expected, StringComparison.Ordinal))
            throw new InvalidDataException("GitHub blob hash mismatch");
    }

    [GeneratedRegex(@"^db/podcasts/RadioDotNet-(\d+)/index\.md$")]
    private static partial Regex MetadataPath();
    [GeneratedRegex(@"^input/Radio/Transcriptions/RadioDotNet-(\d+)\.txt$")]
    private static partial Regex TranscriptPath();
    [GeneratedRegex(@"^[a-f0-9]{40}$")]
    private static partial Regex Hash();
}
