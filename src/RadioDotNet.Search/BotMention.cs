using System.Text.RegularExpressions;

namespace RadioDotNet.Search;

internal static partial class BotMention
{
    public static string Remove(string text, string? username)
    {
        if (string.IsNullOrEmpty(username)) return text;
        // Match a whole standalone username, preserving email addresses and /command@bot.
        var pattern = @"(?<![\w@/])@" + Regex.Escape(username) + @"(?!\w)[,:]?";
        var cleaned = Regex.Replace(text, pattern, " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Whitespace().Replace(cleaned, " ").Trim();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
