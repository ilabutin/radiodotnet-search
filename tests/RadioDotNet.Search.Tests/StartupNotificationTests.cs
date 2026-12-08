using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot;
using Telegram.Bot.Exceptions;

namespace RadioDotNet.Search.Tests;

public sealed class StartupNotificationTests
{
    private const string Commit = "4da8890ccc36d198f0d3b371ec2697aeeb84884b";

    private sealed class TelegramStub : HttpMessageHandler
    {
        public List<(long Chat, string Text)> Messages { get; } = [];
        public long? BlockedChat { get; init; }
        public long? SlowChat { get; init; }
        public bool Conflict { get; init; }
        public TaskCompletionSource ThirdPoll { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int polls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/getUpdates", StringComparison.Ordinal))
            {
                if (Conflict) return Response(HttpStatusCode.Conflict,
                    """{"ok":false,"error_code":409,"description":"Conflict"}""");
                if (Interlocked.Increment(ref polls) > 2)
                {
                    ThirdPoll.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                return Response(HttpStatusCode.OK, """{"ok":true,"result":[]}""");
            }
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var chat = long.Parse(payload.RootElement.GetProperty("chat_id").ToString());
            var text = payload.RootElement.GetProperty("text").GetString()!;
            lock (Messages) Messages.Add((chat, text));
            if (chat == SlowChat) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            if (chat == BlockedChat) return Response(HttpStatusCode.Forbidden,
                """{"ok":false,"error_code":403,"description":"Forbidden: bot was blocked by the user"}""");
            return Response(HttpStatusCode.OK,
                """{"ok":true,"result":{"message_id":1,"date":0,"chat":{"id":1,"type":"private"},"text":"ok"}}""");
        }

        private static HttpResponseMessage Response(HttpStatusCode status, string body) => new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    [Theory]
    [InlineData("1.0.0+4da8890ccc36d198f0d3b371ec2697aeeb84884b", Commit)]
    [InlineData("1.0.0+ABCDEF1234567", "abcdef1234567")]
    [InlineData("1.0.0+abcdef1234567.metadata", "abcdef1234567")]
    [InlineData("1.0.0+unknown", "unknown")]
    [InlineData("1.0.0", "unknown")]
    [InlineData(null, "unknown")]
    [InlineData("1.0.0+not-a-commit", "unknown")]
    public void ExtractsCommitFromBuildMetadata(string? version, string expected) =>
        Assert.Equal(expected, BuildVersion.ExtractCommit(version));

    [Fact]
    public async Task NotifiesExactlyConfiguredAdminsWithBuildCommit()
    {
        using var stub = new TelegramStub();
        using var http = new HttpClient(stub);
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        await StartupNotifier.Notify(bot, new HashSet<long> { 10, 20 }, Commit, NullLogger.Instance, default);
        Assert.Equal(new long[] { 10, 20 }, stub.Messages.Select(m => m.Chat).Order());
        Assert.All(stub.Messages, m =>
        {
            Assert.Contains("Бот запущен и готов к поиску", m.Text);
            Assert.Contains(Commit, m.Text);
        });
    }

    [Fact]
    public async Task BlockedAdminAndTimeoutDoNotPreventOtherNotifications()
    {
        using var stub = new TelegramStub { BlockedChat = 10, SlowChat = 20 };
        using var http = new HttpClient(stub);
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        await StartupNotifier.Notify(bot, new HashSet<long> { 10, 20, 30 }, Commit, NullLogger.Instance,
            default, TimeSpan.FromMilliseconds(100));
        Assert.Equal(new long[] { 10, 20, 30 }, stub.Messages.Select(m => m.Chat).Order());
    }

    [Fact]
    public async Task EmptyAdminListDoesNotSendMessages()
    {
        using var stub = new TelegramStub();
        using var http = new HttpClient(stub);
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        await StartupNotifier.Notify(bot, new HashSet<long>(), Commit, NullLogger.Instance, default);
        Assert.Empty(stub.Messages);
    }

    [Fact]
    public async Task UnknownRevisionIsExplicitlyReported()
    {
        using var stub = new TelegramStub();
        using var http = new HttpClient(stub);
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        await StartupNotifier.Notify(bot, new HashSet<long> { 10 }, "unknown", NullLogger.Instance, default);
        Assert.Contains("локальная сборка (SHA не указан)", Assert.Single(stub.Messages).Text);
    }

    [Fact]
    public async Task ShutdownCancellationIsNotSwallowed()
    {
        using var stub = new TelegramStub();
        using var http = new HttpClient(stub);
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartupNotifier.Notify(
            bot, new HashSet<long> { 10 }, Commit, NullLogger.Instance, stop.Token));
        Assert.Empty(stub.Messages);
    }

    [Fact]
    public async Task PollingSendsOneNotificationPerStartupNotEveryPoll()
    {
        using var fixture = new ArchiveFixture();
        using var stub = new TelegramStub();
        using var http = new HttpClient(stub);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        using var worker = Worker(fixture, http);
        var polling = worker.Poll(bot, "ExampleBot", stop.Token);
        await stub.ThirdPoll.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => polling);
        Assert.Equal(10, Assert.Single(stub.Messages).Chat);
        Assert.True(File.Exists(Path.Combine(fixture.Directory, "heartbeat")));
    }

    [Fact]
    public async Task FailedPollingDoesNotAnnounceSuccessfulStartup()
    {
        using var fixture = new ArchiveFixture();
        using var stub = new TelegramStub { Conflict = true };
        using var http = new HttpClient(stub);
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        using var worker = Worker(fixture, http);
        await Assert.ThrowsAsync<ApiRequestException>(() => worker.Poll(bot, "ExampleBot", default));
        Assert.Empty(stub.Messages);
    }

    private static BotWorker Worker(ArchiveFixture fixture, HttpClient http) => new(
        new BotOptions("", fixture.Directory, TimeSpan.FromDays(1), new HashSet<long> { 10 }),
        new GitHubArchive(http, NullLogger<GitHubArchive>.Instance),
        new QueryStatisticsStore(Path.Combine(fixture.Directory, "statistics.sqlite3")),
        NullLogger<BotWorker>.Instance);
}
