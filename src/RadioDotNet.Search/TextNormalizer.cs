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
    // Match technical synonyms after stemming, so Russian inflections work as well.
    private sealed record TermRule(string[] Words, string Value);
    private static readonly Dictionary<string, TermRule[]> TechnicalTerms = BuildTechnicalTerms();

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

    public static string[] Tokens(string text)
    {
        var words = StemmedWords(text);
        var result = new List<string>();
        for (var i = 0; i < words.Length;)
        {
            var rule = TechnicalTerms.TryGetValue(words[i], out var candidates)
                ? candidates.FirstOrDefault(r => i + r.Words.Length <= words.Length
                    && words.AsSpan(i, r.Words.Length).SequenceEqual(r.Words)) : null;
            result.Add(rule?.Value ?? words[i]);
            i += rule?.Words.Length ?? 1;
        }
        return result.ToArray();
    }

    public static string Normalize(string text) => string.Join(' ', Tokens(text));

    public static string MatchExpression(string[] words, bool broad = false) =>
        string.Join(broad ? " OR " : " AND ", words.Select(w => $"\"{w}\""));

    private static Dictionary<string, TermRule[]> BuildTechnicalTerms()
    {
        (string Term, string[] Variants)[] groups =
        [
            ("finalizer", ["finalizer", "finalizers", "finaliser", "finalisers",
                "финалайзер", "файналайзер", "финализатор"])
        ];
        var rules = new Dictionary<string, TermRule>(StringComparer.Ordinal);
        void Add(string pattern, string term)
        {
            var words = StemmedWords(pattern);
            var key = string.Join(' ', words);
            var value = string.Concat(StemmedWords(term));
            if (words.Length == 0 || value.Length == 0) throw new InvalidDataException("Empty vocabulary rule");
            if (rules.TryGetValue(key, out var previous) && previous.Value != value)
                throw new InvalidDataException($"Conflicting vocabulary rules: {pattern}");
            rules[key] = new TermRule(words, value);
        }
        foreach (var (term, variants) in groups)
            foreach (var variant in variants) Add(variant, term);
        foreach (var pair in ReviewedVocabulary.Pairs.Where(p => p.Decision == "add"))
        {
            Add(pair.Term, pair.Term);
            Add(pair.Variant, pair.Term);
        }
        return rules.Values.GroupBy(r => r.Words[0]).ToDictionary(g => g.Key,
            g => g.OrderByDescending(r => r.Words.Length).ToArray(), StringComparer.Ordinal);
    }

    private static string[] StemmedWords(string text) => Word().Matches(Canonical(text))
        .Select(m => Stem(m.Value)).ToArray();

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
