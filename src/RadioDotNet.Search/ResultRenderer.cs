using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace RadioDotNet.Search;

public static partial class ResultRenderer
{
    public static string Timestamp(double value)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(value)));
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    public static string Link(string url, string label) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? $"<a href=\"{Escape(url)}\">{Escape(label)}</a>" : Escape(label);

    public static string VideoAt(string url, double start)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        var builder = new UriBuilder(uri);
        var parameters = builder.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Uri.UnescapeDataString(p.Split('=')[0]) is not ("t" or "start")).ToList();
        parameters.Add($"t={Math.Max(0, (int)start - 5)}");
        builder.Query = string.Join('&', parameters);
        return builder.Uri.AbsoluteUri;
    }

    public static string Page(SearchResult result, int page = 0)
    {
        if (result.Hits.Length == 0)
            return "Ничего не найдено. Попробуйте другое название или более короткий запрос.";
        if (page < 0 || page * 5 >= result.Hits.Length) throw new ArgumentOutOfRangeException(nameof(page));
        var text = Render(result, page, false);
        // Telegram counts UTF-16 code units after HTML entity parsing.
        return WebUtility.HtmlDecode(Tags().Replace(text, "")).Length <= 3900
            ? text : Render(result, page, true);
    }

    private static string Render(SearchResult result, int page, bool compact)
    {
        var output = new StringBuilder($"Поиск: <b>{Escape(Clip(result.Query, 100))}</b>\n");
        if (result.Expanded) output.AppendLine("Также найдены выпуски по части слов запроса.");
        var position = page * 5;
        foreach (var hit in result.Hits.Skip(position).Take(5))
        {
            position++;
            output.AppendLine().Append("<b>").Append(Escape($"{position}. №{hit.Number} · {Clip(hit.Title, compact ? 65 : 85)}"))
                .Append("</b>");
            if (hit.Date.Length > 0) output.Append(" · ").Append(Escape(hit.Date));
            output.AppendLine();
            if (hit.PartialMatch) output.AppendLine("Совпадение по части слов");
            foreach (var moment in hit.Moments)
            {
                var label = moment.Start is { } start ? Timestamp(start) : "Описание выпуска";
                output.Append(hit.Video.Length > 0 && moment.Start is { } time
                    ? Link(VideoAt(hit.Video, time), label) : Escape(label));
                if (moment.Subject.Length > 0)
                    output.Append(" · ").Append(Escape(Clip(moment.Subject, compact ? 50 : 75)));
                if (moment.MetadataOnly) output.Append(" (найдено в описании)");
                output.AppendLine();
                if (moment.Excerpt.Length > 0)
                    output.AppendLine(Excerpt(moment.Excerpt, result.Query, compact ? 95 : 155));
                if (moment.Links.Length > 0)
                {
                    var links = moment.Links.Take(2).Select((url, i) => Link(url, (i + 1).ToString())).ToList();
                    if (moment.Links.Length > 2)
                        links.Add(Link($"https://github.com/DotNetRu/Audit/blob/master/db/podcasts/RadioDotNet-{hit.Number}/index.md", "все"));
                    output.AppendLine("Материалы темы: " + string.Join(" · ", links));
                }
            }
            if (hit.Home.Length > 0) output.AppendLine(Link(hit.Home, "Страница выпуска"));
        }
        return output.ToString().TrimEnd();
    }

    public static string Clip(string text, int length)
    {
        text = Whitespace().Replace(text, " ").Trim();
        if (text.Length <= length) return text;
        var end = length - 1;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end].TrimEnd() + "…";
    }

    public static string Excerpt(string text, string query, int length)
    {
        text = Whitespace().Replace(text, " ").Trim();
        var words = TextNormalizer.Tokens(query).ToHashSet();
        var firstMatch = MatchingSpans(text, words).FirstOrDefault();
        var prefix = "";
        if (firstMatch.Length > 0 && firstMatch.Start > length / 2 && text.Length > length)
        {
            var start = Math.Max(0, firstMatch.Start - length / 3);
            if (char.IsLowSurrogate(text[start])) start--;
            text = text[start..];
            prefix = "…";
        }
        text = Clip(text, length - prefix.Length);
        var output = new StringBuilder(prefix);
        var offset = 0;
        foreach (var match in MatchingSpans(text, words))
        {
            output.Append(Escape(text[offset..match.Start]));
            output.Append("<b>").Append(Escape(text.Substring(match.Start, match.Length))).Append("</b>");
            offset = match.Start + match.Length;
        }
        return output.Append(Escape(text[offset..])).ToString();
    }

    private static IEnumerable<(int Start, int Length)> MatchingSpans(string text, HashSet<string> query)
    {
        var words = HighlightWord().Matches(text).ToArray();
        for (var i = 0; i < words.Length; i++)
            for (var count = 1; count <= 3 && i + count <= words.Length; count++)
            {
                var start = words[i].Index;
                var end = words[i + count - 1].Index + words[i + count - 1].Length;
                var normalized = TextNormalizer.Tokens(text[start..end]);
                if (normalized.Length != 1 || !query.Contains(normalized[0])) continue;
                yield return (start, end - start);
                i += count - 1;
                break;
            }
    }

    private static string Escape(string value) => WebUtility.HtmlEncode(value);
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tags();
    [GeneratedRegex(@"\.NET\b|[^\W_]+(?:#|\+\+)?", RegexOptions.IgnoreCase)]
    private static partial Regex HighlightWord();
}
