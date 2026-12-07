using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RadioDotNet.Search;

public sealed partial class AdminStatistics(IReadOnlySet<long> adminIds, QueryStatisticsStore store)
{
    public const string Usage = "Используйте /stats N, где N — число дней от 1 до 3650. Например: /stats 30. Без N — 7 дней.";

    public static HashSet<long> ParseAdminIds(string? value)
    {
        var ids = new HashSet<long>();
        foreach (var item in (value ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!long.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                throw new ArgumentException("TELEGRAM_ADMIN_IDS must contain positive numeric Telegram user IDs");
            ids.Add(id);
        }
        return ids;
    }

    // A non-null reply means this input is an admin request, never a search query.
    public string? Reply(string text, long userId, bool privateChat)
    {
        text = text.Trim();
        var command = StatsCommand().Match(text);
        var question = StatsQuestion().Match(text);
        if (!command.Success && !question.Success) return null;
        if (!adminIds.Contains(userId)) return "Статистика доступна только администраторам бота.";
        if (!privateChat) return "Запросите статистику в личном чате с ботом.";
        var value = command.Success ? command.Groups[1].Value.Trim() : question.Groups[1].Value;
        var days = 7;
        if (value.Length > 0 && (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out days)
                                || days is < 1 or > 3650)) return Usage;
        var report = store.Report(days);
        var output = new StringBuilder($"Наиболее частые поисковые запросы за {days} дн.\n");
        output.AppendLine($"Всего поисков: {report.Total}; разных запросов: {report.UniqueQueries}.");
        output.AppendLine($"Без результатов: {report.WithoutResults}.");
        if (report.Total == 0) return output.Append("За этот период запросов ещё нет.").ToString();
        output.AppendLine();
        for (var i = 0; i < report.Top.Length; i++)
            output.AppendLine($"{i + 1}. {ResultRenderer.Clip(report.Top[i].Query, 200)} — {report.Top[i].Count}");
        return output.ToString().TrimEnd();
    }

    [GeneratedRegex(@"^/stats(?:@[a-zA-Z0-9_]+)?(?:\s+(.*))?$", RegexOptions.Singleline)]
    private static partial Regex StatsCommand();
    [GeneratedRegex(@"^наиболее\s+частые\s+поисковые\s+запросы\s+за\s+(\d+)\s+(?:день|дня|дней)\s*[?.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex StatsQuestion();
}
