using System.Text.RegularExpressions;
using Lucene.Net.Tartarus.Snowball.Ext;

namespace RadioDotNet.Search;

public static partial class TextNormalizer
{
    // Generated Snowball stemmers are mutable: never share instances across workers.
    [ThreadStatic] private static RussianStemmer? russian;
    private static readonly (string Alias, string Value)[] Aliases =
    [
        ("си шарп", "csharp"), ("сишарп", "csharp"), ("шарп", "csharp"),
        ("эф шарп", "fsharp"), ("дотнет", "dotnet"), ("дотнэт", "dotnet"),
        ("бенчмаркдотнет", "benchmarkdotnet"), ("нейтив аот", "native aot")
    ];

    public static string Canonical(string text)
    {
        text = text.ToLowerInvariant().Replace('ё', 'е');
        text = BenchmarkDotNet().Replace(text, " benchmarkdotnet ");
        text = PublicApiGenerator().Replace(text, " publicapigenerator ");
        text = CSharp().Replace(text, " csharp ");
        text = FSharp().Replace(text, " fsharp ");
        text = Cpp().Replace(text, " cpp ");
        text = DotNet().Replace(text, " dotnet ");
        foreach (var (alias, value) in Aliases)
            text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(alias) + @"(?!\w)", value);
        return text;
    }

    public static string[] Tokens(string text) => Word().Matches(Canonical(text))
        .Select(m => Stem(m.Value)).ToArray();

    public static string Normalize(string text) => string.Join(' ', Tokens(text));

    public static string MatchExpression(string[] words, bool broad = false) =>
        string.Join(broad ? " OR " : " AND ", words.Select(w => $"\"{w}\""));

    private static string Stem(string word)
    {
        if (!RussianWord().IsMatch(word)) return word;
        russian ??= new RussianStemmer();
        russian.SetCurrent(word);
        russian.Stem();
        return russian.Current;
    }

    [GeneratedRegex(@"[^\W_]+")]
    private static partial Regex Word();
    [GeneratedRegex(@"^[а-я]+$")]
    private static partial Regex RussianWord();
    [GeneratedRegex(@"(?<!\w)[cс]\s*#")]
    private static partial Regex CSharp();
    [GeneratedRegex(@"(?<!\w)f\s*#")]
    private static partial Regex FSharp();
    [GeneratedRegex(@"(?<!\w)c\+\+")]
    private static partial Regex Cpp();
    [GeneratedRegex(@"(?<!\w)\.net\b")]
    private static partial Regex DotNet();
    [GeneratedRegex(@"(?<!\w)(?:benchmark|бенчмарк)\s*(?:\.net|dotnet|дотнет[а-я]*)(?!\w)")]
    private static partial Regex BenchmarkDotNet();
    [GeneratedRegex(@"(?<!\w)public\s*api\s*generator(?!\w)")]
    private static partial Regex PublicApiGenerator();
}
