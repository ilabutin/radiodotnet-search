using System.Globalization;
using System.Text.Json;
using System.Text.Encodings.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RadioDotNet.Search;

public static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task<int> Main(string[] args)
    {
        var arguments = args.ToList();
        var directory = TakeOption(arguments, "--data-dir")
            ?? Environment.GetEnvironmentVariable("DATA_DIR") ?? "data";
        var command = arguments.FirstOrDefault() ?? "help";
        if (arguments.Count > 0) arguments.RemoveAt(0);
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };
        try
        {
            switch (command)
            {
                case "version" or "--version":
                    RequireNoArguments(arguments);
                    Console.WriteLine(BuildVersion.Commit);
                    return 0;
                case "update":
                    var force = arguments.Remove("--force");
                    RequireNoArguments(arguments);
                    using (var factory = LoggerFactory.Create(ConfigureLogging))
                    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                    {
                        var summary = await new GitHubArchive(http, factory.CreateLogger<GitHubArchive>())
                            .Update(directory, force, shutdown.Token);
                        Console.WriteLine(JsonSerializer.Serialize(summary, Json));
                    }
                    return 0;
                case "search":
                    var json = arguments.Remove("--json");
                    var limitText = TakeOption(arguments, "--limit") ?? "10";
                    if (!int.TryParse(limitText, out var limit)) throw new ArgumentException("Invalid --limit");
                    if (arguments.Count != 1) throw new ArgumentException("Usage: search \"query\" [--limit 10] [--json]");
                    var result = new SearchEngine(Path.Combine(directory, "index.sqlite3")).Search(arguments[0], limit);
                    if (json) Console.WriteLine(JsonSerializer.Serialize(result, Json));
                    else Print(result);
                    return 0;
                case "analyze-vocabulary":
                    var output = TakeOption(arguments, "--output") ?? Path.Combine(directory, "vocabulary-candidates.json");
                    var countText = TakeOption(arguments, "--limit") ?? "200";
                    if (!int.TryParse(countText, out var count) || count is < 1 or > 2000)
                        throw new ArgumentException("--limit must be between 1 and 2000");
                    RequireNoArguments(arguments);
                    var cachedEpisodes = CachedArchive.Load(directory);
                    var report = VocabularyAnalyzer.Analyze(cachedEpisodes, count);
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                    await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report,
                        new JsonSerializerOptions(Json) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), shutdown.Token);
                    Console.WriteLine($"Analyzed {report.Episodes} episodes, {report.Segments} utterances; " +
                        $"{report.Candidates.Length} candidates saved to {output}");
                    return 0;
                case "health":
                    RequireNoArguments(arguments);
                    var heartbeat = Path.Combine(directory, "heartbeat");
                    if (!File.Exists(heartbeat) || DateTime.UtcNow - File.GetLastWriteTimeUtc(heartbeat) > TimeSpan.FromMinutes(3)) return 1;
                    using (SearchIndex.Open(Path.Combine(directory, "index.sqlite3"))) { }
                    return 0;
                case "bot":
                    RequireNoArguments(arguments);
                    var token = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
                    if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("Set TELEGRAM_BOT_TOKEN");
                    var intervalText = Environment.GetEnvironmentVariable("UPDATE_INTERVAL_SECONDS") ?? "86400";
                    if (!int.TryParse(intervalText, out var interval) || interval < 60)
                        throw new ArgumentException("UPDATE_INTERVAL_SECONDS must be an integer of at least 60");
                    var builder = Host.CreateApplicationBuilder();
                    builder.Logging.ClearProviders();
                    ConfigureLogging(builder.Logging);
                    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(45));
                    var adminIds = AdminStatistics.ParseAdminIds(Environment.GetEnvironmentVariable("TELEGRAM_ADMIN_IDS"));
                    builder.Services.AddSingleton(new BotOptions(token, directory, TimeSpan.FromSeconds(interval), adminIds));
                    builder.Services.AddSingleton(new QueryStatisticsStore(Path.Combine(directory, "statistics.sqlite3")));
                    builder.Services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
                    builder.Services.AddSingleton<GitHubArchive>();
                    builder.Services.AddHostedService<BotWorker>();
                    using (var host = builder.Build()) await host.RunAsync(shutdown.Token);
                    return 0;
                case "help" or "--help" or "-h":
                    Console.WriteLine("""
                        RadioDotNet.Search [.NET 10]
                          update [--force]                  Import public GitHub sources
                          search "query" [--limit 10] [--json]
                          analyze-vocabulary [--output FILE] [--limit 200]
                          bot                               Run Telegram bot and periodic importer
                          health                            Check polling heartbeat and index
                          version                           Print the Git commit of this build
                        Global option: --data-dir PATH (default: DATA_DIR or ./data)
                        """);
                    return 0;
                default: throw new ArgumentException($"Unknown command: {command}");
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return 0; }
        catch (Exception ex)
        {
            // Exception URLs from Telegram clients may contain the bot token; don't print them.
            Console.Error.WriteLine(ex is ArgumentException or FormatException or InvalidDataException
                ? ex.Message : $"Command failed ({ex.GetType().Name}). Check configuration and connectivity.");
            return 1;
        }
    }

    private static void ConfigureLogging(ILoggingBuilder logging) => logging
        .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; })
        .AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

    private static string? TakeOption(List<string> args, string option)
    {
        var index = args.IndexOf(option);
        if (index < 0) return null;
        if (index + 1 >= args.Count) throw new ArgumentException($"Missing value for {option}");
        var value = args[index + 1];
        args.RemoveRange(index, 2);
        return value;
    }

    private static void RequireNoArguments(List<string> args)
    {
        if (args.Count > 0) throw new ArgumentException("Unexpected arguments");
    }

    private static void Print(SearchResult result)
    {
        if (result.Expanded) Console.WriteLine("В конце выдачи добавлены совпадения по части слов.\n");
        foreach (var hit in result.Hits)
        {
            Console.WriteLine($"№{hit.Number} · {hit.Title} · {hit.Date}" + (hit.PartialMatch ? " [часть слов]" : ""));
            foreach (var moment in hit.Moments)
            {
                var time = moment.Start is { } start ? ResultRenderer.Timestamp(start) : "—";
                Console.WriteLine($"  {time} {moment.Subject}" + (moment.MetadataOnly ? " [описание]" : ""));
                Console.WriteLine("  " + ResultRenderer.Clip(moment.Excerpt, 240));
            }
            Console.WriteLine();
        }
        if (result.Hits.Length == 0) Console.WriteLine("Ничего не найдено");
    }
}
