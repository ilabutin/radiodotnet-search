using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace RadioDotNet.Search.Tests;

public sealed class UpdateTests
{
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public string Metadata { get; set; } = "---\nNumber: 1\nTitle: Example\n---\n";
        public string Transcript { get; set; } = "1 2 \"A\" Redis";
        public bool Truncated { get; set; }
        public bool ReturnCorruptDownload { get; set; }
        public int Downloads { get; private set; }
        public List<(string Host, bool Authorized)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add((request.RequestUri!.Host, request.Headers.Authorization is not null));
            var isMetadata = request.RequestUri!.AbsolutePath.Contains("/Audit/", StringComparison.Ordinal);
            var text = isMetadata ? Metadata : Transcript;
            var sha = BlobHash(text);
            string content;
            if (request.RequestUri.Host == "api.github.com")
                content = JsonSerializer.Serialize(new
                {
                    sha = new string('a', 40),
                    truncated = Truncated,
                    tree = new[] { new { type = "blob", sha, path = isMetadata
                        ? "db/podcasts/RadioDotNet-1/index.md" : "input/Radio/Transcriptions/RadioDotNet-1.txt" } }
                });
            else
            {
                Interlocked.Increment(ref downloads);
                Downloads = downloads;
                content = ReturnCorruptDownload ? "corrupted" : text;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content)
            });
        }

        private int downloads;
    }

    private static string BlobHash(string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {bytes.Length}\0"), .. bytes]));
    }

    [Fact]
    public async Task UnchangedSourcesKeepIndexAndAvoidDownloads()
    {
        using var fixture = new ArchiveFixture();
        using var handler = new FakeGitHub();
        using var http = new HttpClient(handler);
        var archive = new GitHubArchive(http, NullLogger<GitHubArchive>.Instance);
        Assert.True((await archive.Update(fixture.Directory, false, default)).Changed);
        var before = File.GetLastWriteTimeUtc(fixture.Index);
        var downloads = handler.Downloads;
        Assert.False((await archive.Update(fixture.Directory, false, default)).Changed);
        Assert.Equal(before, File.GetLastWriteTimeUtc(fixture.Index));
        Assert.Equal(downloads, handler.Downloads);
        Assert.NotEmpty(fixture.Engine.Search("Redis").Hits);
        Assert.All(handler.Requests.Where(r => r.Host != "api.github.com"), r => Assert.False(r.Authorized));
    }

    [Fact]
    public async Task OldNormalizationVersionRebuildsFromCacheWithoutLosingStatistics()
    {
        using var fixture = new ArchiveFixture();
        using var handler = new FakeGitHub { Transcript = "1 2 \"A\" Финалайзеры" };
        using var http = new HttpClient(handler);
        var archive = new GitHubArchive(http, NullLogger<GitHubArchive>.Instance);
        await archive.Update(fixture.Directory, false, default);
        var downloads = handler.Downloads;
        var statistics = new QueryStatisticsStore(Path.Combine(fixture.Directory, "statistics.sqlite3"));
        statistics.Record(1, "finalizer", true);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.Index,
            Pooling = false
        }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE metadata SET value='3' WHERE key='schema_version'";
            command.ExecuteNonQuery();
        }
        Assert.True((await archive.Update(fixture.Directory, false, default)).Changed);
        Assert.Equal(downloads, handler.Downloads);
        Assert.NotEmpty(fixture.Engine.Search("finalizer").Hits);
        Assert.Equal(1, statistics.Report(7).Total);
    }

    [Fact]
    public async Task MalformedUpdatePreservesPreviousWorkingSnapshot()
    {
        using var fixture = new ArchiveFixture();
        var before = await File.ReadAllBytesAsync(fixture.Index);
        using var handler = new FakeGitHub { Transcript = "malformed input" };
        using var http = new HttpClient(handler);
        var archive = new GitHubArchive(http, NullLogger<GitHubArchive>.Instance);
        await Assert.ThrowsAsync<FormatException>(() => archive.Update(fixture.Directory, false, default));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Index));
        Assert.NotEmpty(fixture.Engine.Search("Native AOT").Hits);
    }

    [Fact]
    public async Task TruncatedListingAndCorruptDownloadsAreRejected()
    {
        using var fixture = new ArchiveFixture();
        using var handler = new FakeGitHub { Truncated = true };
        using var http = new HttpClient(handler);
        var archive = new GitHubArchive(http, NullLogger<GitHubArchive>.Instance);
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.Update(fixture.Directory, false, default));
        handler.Truncated = false;
        handler.ReturnCorruptDownload = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.Update(fixture.Directory, false, default));
        Assert.NotEmpty(fixture.Engine.Search("Native AOT").Hits);
    }
}
