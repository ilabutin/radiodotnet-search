namespace RadioDotNet.Search.Tests;

public sealed class StatisticsTests : IDisposable
{
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly string directory = Path.Combine(Path.GetTempPath(), "radiodotnet-stats-" + Guid.NewGuid().ToString("N"));
    private readonly TestClock clock = new();
    private string Database => Path.Combine(directory, "statistics.sqlite3");

    [Fact]
    public void GroupsCaseWhitespaceAndYoWithoutMergingDifferentTechnologies()
    {
        var store = new QueryStatisticsStore(Database, clock);
        store.Record(1, "  СБОРЩИК\n мусора ", true);
        store.Record(2, "сборщик мусора", false);
        store.Record(3, "Ёлка", false);
        store.Record(4, "елка", true);
        store.Record(5, "C#", true);
        store.Record(6, "C++", true);
        var report = store.Report(7);
        Assert.Equal(6, report.Total);
        Assert.Equal(4, report.UniqueQueries);
        Assert.Equal(2, report.WithoutResults);
        Assert.Equal([new("елка", 2), new("сборщик мусора", 2), new("c#", 1), new PopularQuery("c++", 1)], report.Top);
    }

    [Fact]
    public void TimeWindowUsesLastNDaysWithInclusiveBoundary()
    {
        var store = new QueryStatisticsStore(Database, clock);
        var now = clock.Now;
        clock.Now = now.AddDays(-7).AddMilliseconds(-1);
        store.Record(1, "old", true);
        clock.Now = now.AddDays(-7);
        store.Record(2, "boundary", true);
        clock.Now = now.AddDays(-2);
        store.Record(3, "recent", true);
        clock.Now = now.AddMilliseconds(1);
        store.Record(4, "future", true);
        clock.Now = now;
        Assert.Equal(2, store.Report(7).Total);
        Assert.Equal(0, store.Report(1).Total);
        Assert.Equal(3, store.Report(8).Total);
    }

    [Fact]
    public void ReplayIsDeduplicatedAndDataSurvivesReopeningAndReindexing()
    {
        var store = new QueryStatisticsStore(Database, clock);
        store.Record(42, "Redis", false);
        store.Record(42, "Redis", false);
        SearchIndex.Build([new Episode(1, "Example")], Path.Combine(directory, "index.sqlite3"));
        var reopened = new QueryStatisticsStore(Database, clock);
        var report = reopened.Report(1);
        Assert.Equal(1, report.Total);
        Assert.Equal(1, report.WithoutResults);
    }

    [Fact]
    public void LimitsTopTenAndHandlesEmptyDatabase()
    {
        var store = new QueryStatisticsStore(Database, clock);
        Assert.Equal(0, store.Report(7).Total);
        Assert.Empty(store.Report(7).Top);
        for (var i = 1; i <= 12; i++) store.Record(i, $"query {i:00}", true);
        Assert.Equal(12, store.Report(7).UniqueQueries);
        Assert.Equal(10, store.Report(7).Top.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3651)]
    public void RejectsInvalidPeriods(int days) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new QueryStatisticsStore(Database, clock).Report(days));

    [Fact]
    public void AdminCommandsAreAuthorizedBeforeReadingStatistics()
    {
        var store = new QueryStatisticsStore(Database, clock);
        var commands = new AdminStatistics(new HashSet<long> { 123 }, store);
        store.Record(1, "sensitive search", true);
        var denied = commands.Reply("/stats 30", 456, true);
        Assert.Contains("только администраторам", denied);
        Assert.DoesNotContain("sensitive search", denied);
        Assert.Contains("личном чате", commands.Reply("/stats 30", 123, false));
        Assert.Contains("sensitive search", commands.Reply("/stats 30", 123, true));
        Assert.Contains("за 7 дн.", commands.Reply("/stats", 123, true));
        Assert.Contains("за 30 дн.", commands.Reply("/stats@ExampleBot 30", 123, true));
        Assert.Contains("за 30 дн.", commands.Reply("Наиболее частые поисковые запросы за 30 дней?", 123, true));
        Assert.Null(commands.Reply("Native AOT", 123, true));
        Assert.Equal(AdminStatistics.Usage, commands.Reply("/stats 0", 123, true));
        Assert.Equal(AdminStatistics.Usage, commands.Reply("/stats nope", 123, true));
        Assert.Equal(AdminStatistics.Usage, commands.Reply("/stats 99999999999999", 123, true));
        Assert.Contains("только администраторам", new AdminStatistics(new HashSet<long>(), store).Reply("/stats", 123, true));
    }

    [Fact]
    public void AdminIdsAreExplicitNumericIdsAndInvalidConfigurationFailsClosed()
    {
        Assert.Empty(AdminStatistics.ParseAdminIds(null));
        Assert.Empty(AdminStatistics.ParseAdminIds("  "));
        Assert.Equal(new long[] { 1, 2147483648 }, AdminStatistics.ParseAdminIds("1,2147483648; 1").Order());
        Assert.Throws<ArgumentException>(() => AdminStatistics.ParseAdminIds("@username"));
        Assert.Throws<ArgumentException>(() => AdminStatistics.ParseAdminIds("1,not-an-id"));
        Assert.Throws<ArgumentException>(() => AdminStatistics.ParseAdminIds("-1"));
        Assert.Throws<ArgumentException>(() => AdminStatistics.ParseAdminIds("0"));
    }

    [Fact]
    public void PlainTextStatisticsFitsTelegramLimitEvenWithLongQueries()
    {
        var store = new QueryStatisticsStore(Database, clock);
        for (var i = 1; i <= 10; i++) store.Record(i, i + new string('x', 190) + "<&>", true);
        var reply = new AdminStatistics(new HashSet<long> { 1 }, store).Reply("/stats 3650", 1, true)!;
        Assert.True(reply.Length < 4096);
        Assert.Contains("<&>", reply);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
