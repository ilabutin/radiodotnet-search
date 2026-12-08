using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace RadioDotNet.Search;

public sealed record BotOptions(string Token, string DataDirectory, TimeSpan UpdateInterval,
    IReadOnlySet<long> AdminIds);

public sealed class BotWorker(
    BotOptions options, GitHubArchive archive, QueryStatisticsStore statistics,
    ILogger<BotWorker> logger) : BackgroundService
{
    public const string Help = """
        Пришлите слово или фразу — найду до 10 выпусков RadioDotNet.

        Например: Native AOT, сборщик мусора, BenchmarkDotNet.
        В каждом выпуске покажу до двух моментов, цитату и материалы темы.
        Нажмите на время, чтобы открыть видео с небольшим отступом назад.

        Текст распознан автоматически: названия могут содержать ошибки.
        Совпадения только в описаниях отмечены отдельно.
        У части выпусков ещё нет описаний и ссылок.
        Тексты поисковых запросов учитываются в общей статистике без имён и ID пользователей.
        """;

    private readonly SearchSessionCache sessions = new();
    private readonly SearchEngine search = new(Path.Combine(options.DataDirectory, "index.sqlite3"));
    private readonly LinkPreviewOptions noPreview = new() { IsDisabled = true };
    private readonly AdminStatistics adminStatistics = new(options.AdminIds, statistics);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await archive.Update(options.DataDirectory, false, stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested
                                   && File.Exists(Path.Combine(options.DataDirectory, "index.sqlite3")))
        {
            // Do not continue with an incompatible/corrupt snapshot.
            using var index = SearchIndex.Open(Path.Combine(options.DataDirectory, "index.sqlite3"));
            logger.LogWarning("Initial update failed ({Error}); using existing index", ex.GetType().Name);
        }
        // A dedicated client avoids logging token-bearing URLs through the generic HttpClient pipeline.
        using var telegramHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var bot = new TelegramBotClient(options.Token, telegramHttp);
        var me = await bot.GetMe(stoppingToken);
        logger.LogInformation("Bot @{Username} started", me.Username);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var polling = Poll(bot, me.Username, lifetime.Token);
        var importing = UpdatePeriodically(lifetime.Token);
        // A fatal polling error must stop the worker even while the importer is sleeping.
        await Task.WhenAny(polling, importing);
        await lifetime.CancelAsync();
        await Task.WhenAll(polling, importing);
    }

    private async Task UpdatePeriodically(CancellationToken ct)
    {
        var delay = options.UpdateInterval;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(delay, ct);
            try
            {
                // SQLite and parsing are synchronous; run the importer away from the polling loop.
                await Task.Run(() => archive.Update(options.DataDirectory, false, ct), ct);
                delay = options.UpdateInterval;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Index update failed ({Error}); keeping previous index", ex.GetType().Name);
                delay = TimeSpan.FromSeconds(Math.Min(300, options.UpdateInterval.TotalSeconds));
            }
        }
    }

    internal async Task Poll(ITelegramBotClient bot, string? username, CancellationToken ct)
    {
        var offset = 0;
        var startupNotified = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var updates = await bot.GetUpdates(offset: offset, timeout: 25,
                    allowedUpdates: [UpdateType.Message, UpdateType.CallbackQuery], cancellationToken: ct);
                foreach (var update in updates)
                {
                    try { await Handle(bot, update, ct, username); }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        logger.LogWarning("Could not handle Telegram update ({Error})", ex.GetType().Name);
                    }
                    offset = update.Id + 1;
                }
                await System.IO.File.WriteAllTextAsync(
                    Path.Combine(options.DataDirectory, "heartbeat"), DateTimeOffset.UtcNow.ToString("O"), ct);
                if (!startupNotified)
                {
                    startupNotified = true;
                    await StartupNotifier.Notify(bot, options.AdminIds, BuildVersion.Commit, logger, ct);
                }
            }
            catch (ApiRequestException ex) when (ex.ErrorCode is 401 or 409) { throw; }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Telegram polling failed ({Error}); retrying", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    internal async Task Handle(ITelegramBotClient bot, Update update, CancellationToken ct,
        string? username = null)
    {
        if (update.CallbackQuery is { Data: { } data, Message: { } message } callback)
        {
            var parts = data.Split(':');
            if (parts.Length != 3 || parts[0] != "page" || !int.TryParse(parts[2], out var page))
            {
                await bot.AnswerCallbackQuery(callback.Id, cancellationToken: ct);
                return;
            }
            var result = sessions.Get(parts[1], callback.From.Id, message.Chat.Id);
            if (result is null || page < 0 || page * 5L >= result.Hits.Length)
            {
                await bot.AnswerCallbackQuery(callback.Id,
                    "Запрос устарел или принадлежит другому пользователю. Повторите поиск.", cancellationToken: ct);
                return;
            }
            await bot.AnswerCallbackQuery(callback.Id, cancellationToken: ct);
            try
            {
                await bot.EditMessageText(message.Chat.Id, message.Id, ResultRenderer.Page(result, page),
                    parseMode: ParseMode.Html, replyMarkup: Keyboard(parts[1], page, result.Hits.Length),
                    linkPreviewOptions: noPreview, cancellationToken: ct);
            }
            catch (ApiRequestException ex) when (ex.Message.Contains("message is not modified", StringComparison.Ordinal)) { }
            return;
        }
        if (update.Message is not { Text: { } text, From: { } user } incoming) return;
        text = BotMention.Remove(text, username);
        string? adminReply;
        try { adminReply = adminStatistics.Reply(text, user.Id, incoming.Chat.Type == ChatType.Private); }
        catch (Exception ex)
        {
            logger.LogWarning("Statistics report failed ({Error})", ex.GetType().Name);
            await bot.SendMessage(incoming.Chat.Id, "Статистика временно недоступна. Попробуйте позже.", cancellationToken: ct);
            return;
        }
        if (adminReply is not null)
        {
            await bot.SendMessage(incoming.Chat.Id, adminReply, cancellationToken: ct);
            return;
        }
        var command = text.Split(' ', 2)[0].Split('@')[0];
        if (command is "/start" or "/help")
        {
            await bot.SendMessage(incoming.Chat.Id, Help + (options.AdminIds.Contains(user.Id)
                ? "\n\nДля администратора: /stats N — частые запросы за N дней (по умолчанию 7)." : ""), cancellationToken: ct);
            return;
        }
        if (text.StartsWith('/'))
        {
            await bot.SendMessage(incoming.Chat.Id, "Неизвестная команда. Используйте /help.", cancellationToken: ct);
            return;
        }
        if (!sessions.Allow(user.Id))
        {
            await bot.SendMessage(incoming.Chat.Id, "Подождите секунду перед следующим запросом.", cancellationToken: ct);
            return;
        }
        SearchResult found;
        try { found = search.Search(text); }
        catch (ArgumentException ex)
        {
            await bot.SendMessage(incoming.Chat.Id, ex.Message, cancellationToken: ct);
            return;
        }
        catch (Exception ex)
        {
            logger.LogError("Search failed ({Error})", ex.GetType().Name);
            await bot.SendMessage(incoming.Chat.Id, "Поиск временно недоступен. Попробуйте позже.", cancellationToken: ct);
            return;
        }
        try { statistics.Record(update.Id, found.Query, found.Hits.Length > 0); }
        catch (Exception ex)
        {
            // An analytics failure must not prevent the user from receiving search results.
            logger.LogWarning("Could not record search statistics ({Error})", ex.GetType().Name);
        }
        var key = sessions.Put(user.Id, incoming.Chat.Id, found);
        await bot.SendMessage(incoming.Chat.Id, ResultRenderer.Page(found), parseMode: ParseMode.Html,
            replyMarkup: Keyboard(key, 0, found.Hits.Length), linkPreviewOptions: noPreview, cancellationToken: ct);
    }

    public static InlineKeyboardMarkup? Keyboard(string key, int page, int count)
    {
        var buttons = new List<InlineKeyboardButton>();
        if (page > 0) buttons.Add(InlineKeyboardButton.WithCallbackData("← Назад", $"page:{key}:{page - 1}"));
        if ((page + 1) * 5 < count) buttons.Add(InlineKeyboardButton.WithCallbackData("Ещё 5 →", $"page:{key}:{page + 1}"));
        return buttons.Count > 0 ? new InlineKeyboardMarkup(buttons) : null;
    }
}
