using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace RadioDotNet.Search.Tests;

public sealed class BotStatisticsTests
{
    private sealed class TelegramStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"ok":true,"result":{"message_id":99,"date":0,"chat":{"id":1,"type":"private"},"text":"ok"}}
                    """, System.Text.Encoding.UTF8, "application/json")
            });
    }

    private static Update Incoming(int updateId, long user, string text) => new()
    {
        Id = updateId,
        Message = new Message
        {
            Id = updateId,
            From = new User { Id = user, FirstName = "Test" },
            Chat = new Chat { Id = user, Type = ChatType.Private },
            Text = text
        }
    };

    [Fact]
    public async Task CountsOnlyValidExecutedTelegramSearchesIncludingNoResults()
    {
        using var fixture = new ArchiveFixture();
        var store = new QueryStatisticsStore(Path.Combine(fixture.Directory, "statistics.sqlite3"));
        using var stub = new TelegramStub();
        using var http = new HttpClient(stub);
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        var archive = new GitHubArchive(http, NullLogger<GitHubArchive>.Instance);
        using var worker = new BotWorker(new BotOptions("", fixture.Directory, TimeSpan.FromDays(1), new HashSet<long> { 1 }),
            archive, store, NullLogger<BotWorker>.Instance);
        await worker.Handle(bot, Incoming(1, 1, "/start"), default);
        await worker.Handle(bot, Incoming(2, 1, "/stats 7"), default);
        await worker.Handle(bot, Incoming(3, 2, "/stats 7"), default);
        await worker.Handle(bot, Incoming(4, 3, "/unknown"), default);
        await worker.Handle(bot, Incoming(5, 4, "?!"), default);
        await worker.Handle(bot, Incoming(6, 5, "Native AOT"), default);
        await worker.Handle(bot, Incoming(7, 5, "rate limited query"), default);
        await worker.Handle(bot, Incoming(8, 6, "несуществующееслово"), default);
        var report = store.Report(7);
        Assert.Equal(2, report.Total);
        Assert.Equal(1, report.WithoutResults);
        Assert.Equal([new("native aot", 1), new PopularQuery("несуществующееслово", 1)], report.Top);
    }

    [Fact]
    public async Task GroupSearchAndStatisticsUseQueryWithoutOwnMention()
    {
        using var fixture = new ArchiveFixture();
        var store = new QueryStatisticsStore(Path.Combine(fixture.Directory, "statistics.sqlite3"));
        using var stub = new TelegramStub();
        using var http = new HttpClient(stub);
        var bot = new TelegramBotClient("123456:example-token-for-tests", http);
        var archive = new GitHubArchive(http, NullLogger<GitHubArchive>.Instance);
        using var worker = new BotWorker(new BotOptions("", fixture.Directory, TimeSpan.FromDays(1), new HashSet<long>()),
            archive, store, NullLogger<BotWorker>.Instance);
        var update = Incoming(10, 1, "@ExampleBot Native AOT");
        update.Message!.Chat.Type = ChatType.Supergroup;
        await worker.Handle(bot, update, default, "ExampleBot");
        var report = store.Report(7);
        Assert.Equal(1, report.Total);
        Assert.Equal(0, report.WithoutResults);
        Assert.Equal("native aot", Assert.Single(report.Top).Query);

        await worker.Handle(bot, Incoming(11, 2, "@ExampleBot"), default, "ExampleBot");
        Assert.Equal(1, store.Report(7).Total);
    }
}
