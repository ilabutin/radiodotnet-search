using Microsoft.Extensions.Logging;
using Telegram.Bot;

namespace RadioDotNet.Search;

internal static class StartupNotifier
{
    public static async Task Notify(ITelegramBotClient bot, IReadOnlySet<long> admins, string commit,
        ILogger logger, CancellationToken ct, TimeSpan? timeout = null)
    {
        var version = commit == "unknown" ? "локальная сборка (SHA не указан)" : commit;
        var text = $"Бот запущен и готов к поиску.\nВерсия: {version}";
        await Parallel.ForEachAsync(admins, new ParallelOptions
        {
            MaxDegreeOfParallelism = 4,
            CancellationToken = ct
        }, async (admin, token) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
            try
            {
                await bot.SendMessage(admin, text, cancellationToken: deadline.Token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // A blocked bot, an unopened private chat or a timeout must not stop startup.
                logger.LogWarning("Could not notify admin {AdminId} about startup ({Error})",
                    admin, ex.GetType().Name);
            }
        });
    }
}
