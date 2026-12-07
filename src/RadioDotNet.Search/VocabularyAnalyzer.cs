using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lucene.Net.Tartarus.Snowball.Ext;

namespace RadioDotNet.Search;

public sealed record VocabularyExample(int Episode, double Start, string Subject, string Text, string Video);
public sealed record VocabularyCandidate(string Term, string Variant, int Occurrences, int Episodes,
    int SharedTopics, double PhoneticSimilarity, bool AlreadyEquivalent, VocabularyExample[] Examples);
public sealed record VocabularyReport(int Episodes, int Segments, int EnglishTerms, int RussianVariants,
    VocabularyCandidate[] Candidates);

/// <summary>Offline, heuristic candidate discovery. Output always needs human review.</summary>
public static partial class VocabularyAnalyzer
{
    private sealed class Term(string text)
    {
        public string Text { get; } = text;
        public int Occurrences { get; set; }
        public bool InTitle { get; set; }
        public HashSet<int> Episodes { get; } = [];
        public HashSet<(int, double)> Topics { get; } = [];
    }

    private sealed class Variant(string text)
    {
        public string Text { get; set; } = text;
        public int Occurrences { get; set; }
        public HashSet<int> Episodes { get; } = [];
        public HashSet<(int, double)> Topics { get; } = [];
        public List<VocabularyExample> Examples { get; } = [];
    }

    private static readonly HashSet<string> EnglishStop = new(("the and for with from this that " +
        "into how what why when where now new more not are you your our their they will can has " +
        "have using use used its all part available introducing introduction announcing improvements " +
        "improved improvement release released releases preview news update updates whats welcome " +
        "getting get started better best most about should things know does one two first second " +
        "any some other also than then there here just like only very much way was were but which " +
        "could would without between through over under after before really need want such next").Split(' '));
    private static readonly HashSet<string> RussianStop = new(("это как что все вот так там уже еще " +
        "или для про при над под без есть был быть будут этот этого этой этих если когда чтобы " +
        "потому который которая которые того такой такая такие тоже только очень просто можно " +
        "нужно надо давайте например вообще теперь даже более менее много мало один два три " +
        "может конечно значит собственно действительно соответственно хорошо здесь сейчас " +
        "сегодня потом дальше самом самый сама сами она они оно нас вам вас мне мне его ему " +
        "себя свое свои наших ваших каких каких-то какихто каждом каждый какая сколько какой " +
        "том тем чем чем-то причем ничего чего чего-то этого-то итоге случае смысле общем " +
        "сказать говорит говорим говорили будем сделать делает делать использовать получается").Split(' '));

    public static VocabularyReport Analyze(Episode[] episodes, int limit = 200)
    {
        var terms = new Dictionary<string, Term>(StringComparer.Ordinal);
        void AddEnglish(string text, int number, double topicStart, bool inTitle)
        {
            var words = LatinWord().Matches(text).ToArray();
            for (var i = 0; i < words.Length; i++)
                for (var count = 1; count <= 3 && i + count <= words.Length; count++)
                {
                    var group = words.Skip(i).Take(count).ToArray();
                    if (group.Any(w => w.Value.Length < 3 || EnglishStop.Contains(w.Value.ToLowerInvariant()))) continue;
                    if (count > 1 && group.Skip(1).Where((w, j) =>
                        !string.IsNullOrWhiteSpace(text[(group[j].Index + group[j].Length)..w.Index])).Any()) continue;
                    var value = string.Join(' ', group.Select(w => w.Value.TrimEnd('.')));
                    var key = value.ToLowerInvariant();
                    if (!terms.TryGetValue(key, out var term)) terms[key] = term = new Term(value);
                    term.Occurrences++;
                    term.InTitle |= inTitle;
                    term.Episodes.Add(number);
                    term.Topics.Add((number, topicStart));
                }
        }
        foreach (var ep in episodes)
        {
            AddEnglish(ep.Title, ep.Number, -1, true);
            foreach (var topic in ep.Topics) AddEnglish(topic.Subject, ep.Number, topic.Start, true);
            foreach (var segment in ep.Segments)
                AddEnglish(segment.Text, ep.Number, EpisodeParser.TopicAt(ep.Topics, segment.Start)?.Start ?? -1, false);
        }
        var selectedTerms = terms.Values.Where(t => t.Text.Length >= 4 && t.Text.Length <= 35
            && (t.InTitle || (t.Occurrences >= 3 && t.Episodes.Count >= 2)))
            .Select(t => (Term: t, Sound: Sound(t.Text)))
            .Where(t => Skeleton(t.Sound).Length >= 2).ToArray();
        var skeletons = selectedTerms.Select(t => Skeleton(t.Sound)).ToHashSet();
        var initialKeys = skeletons.Select(s => s[0]).ToHashSet();
        var variants = new Dictionary<string, Variant>();
        var stemmer = new RussianStemmer();
        var stemCache = new Dictionary<string, string>();
        string Stem(string word)
        {
            if (stemCache.TryGetValue(word, out var value)) return value;
            stemmer.SetCurrent(word);
            stemmer.Stem();
            return stemCache[word] = stemmer.Current;
        }
        var russianStopStems = RussianStop.Select(Stem).ToHashSet();
        foreach (var ep in episodes)
            foreach (var segment in ep.Segments)
            {
                var text = segment.Text.ToLowerInvariant().Replace('ё', 'е');
                var words = RussianWord().Matches(text).ToArray();
                var topic = EpisodeParser.TopicAt(ep.Topics, segment.Start);
                var seen = new HashSet<string>();
                for (var i = 0; i < words.Length; i++)
                    for (var count = 1; count <= 3 && i + count <= words.Length; count++)
                    {
                        var group = words.Skip(i).Take(count).ToArray();
                        if (group.Any(w => w.Length < 3 || RussianStop.Contains(w.Value))) continue;
                        if (count > 1 && group.Skip(1).Where((w, j) =>
                            !string.IsNullOrWhiteSpace(text[(group[j].Index + group[j].Length)..w.Index])).Any()) continue;
                        var stems = group.Select(w => Stem(w.Value)).ToArray();
                        if (stems.Any(russianStopStems.Contains)) continue;
                        var key = string.Join(' ', stems);
                        if (key.Length is < 3 or > 35 || !seen.Add(key)) continue;
                        var surface = string.Join(' ', group.Select(w => w.Value));
                        var skeleton = Skeleton(Sound(key));
                        if (skeleton.Length < 2 || !initialKeys.Contains(skeleton[0])) continue;
                        // Exact skeletons retain recall; fuzzy ones are matched after frequency filtering.
                        // Stemming can damage loanwords (e.g. вижуал), so also keep the surface form.
                        if (count > 1 && !skeletons.Contains(skeleton) && !skeletons.Contains(Skeleton(Sound(surface)))) continue;
                        if (!variants.TryGetValue(key, out var variant))
                            variants[key] = variant = new Variant(surface);
                        variant.Occurrences++;
                        variant.Episodes.Add(ep.Number);
                        variant.Topics.Add((ep.Number, topic?.Start ?? -1));
                        if (variant.Examples.Count < 3 && !variant.Examples.Any(e => e.Episode == ep.Number))
                            variant.Examples.Add(new VocabularyExample(ep.Number, segment.Start, topic?.Subject ?? "",
                                segment.Text, ep.Video.Length > 0 ? ResultRenderer.VideoAt(ep.Video, segment.Start + 5) : ""));
                    }
            }
        var selectedVariants = variants.Where(kv => kv.Value.Occurrences >= 2)
            .SelectMany(kv => new[] { Sound(kv.Key), Sound(kv.Value.Text) }.Distinct()
                .Select(sound => (Sound: sound, Variant: kv.Value))).ToArray();
        var buckets = selectedVariants.GroupBy(v => Skeleton(v.Sound)[0])
            .ToDictionary(g => g.Key, g => g.ToArray());
        var candidates = new List<VocabularyCandidate>();
        foreach (var (term, sound) in selectedTerms)
        {
            var skeleton = Skeleton(sound);
            if (!buckets.TryGetValue(skeleton[0], out var bucket)) continue;
            foreach (var variant in bucket)
            {
                var otherKey = Skeleton(variant.Sound);
                if (Math.Abs(skeleton.Length - otherKey.Length) > 1) continue;
                var distance = Distance(skeleton, otherKey);
                if (distance > (skeleton.Length >= 5 ? 1 : 0)) continue;
                var similarity = 1.0 - (double)Distance(sound, variant.Sound) / Math.Max(sound.Length, variant.Sound.Length);
                if (similarity < 0.55 || (distance > 0 && similarity < 0.75)) continue;
                var v = variant.Variant;
                var shared = v.Topics.Count(term.Topics.Contains);
                if (shared == 0 || (skeleton.Length < 3 && (shared < 2 || similarity < 0.8))) continue;
                if (v.Episodes.Count < 2 && v.Occurrences < 5 && similarity < 0.85) continue;
                candidates.Add(new VocabularyCandidate(term.Text, v.Text, v.Occurrences, v.Episodes.Count,
                    shared, Math.Round(similarity, 3),
                    TextNormalizer.Normalize(term.Text) == TextNormalizer.Normalize(v.Text), v.Examples.ToArray()));
            }
        }
        return new VocabularyReport(episodes.Length, episodes.Sum(e => e.Segments.Length), selectedTerms.Length,
            variants.Count(kv => kv.Value.Occurrences >= 2), candidates
                .GroupBy(c => (c.Term, c.Variant)).Select(g => g.MaxBy(c => c.PhoneticSimilarity)!)
                .OrderByDescending(c => c.PhoneticSimilarity * 2
                + Math.Log(1 + c.Episodes) * 0.2 + Math.Min(c.SharedTopics, 10) * 0.05)
                .ThenByDescending(c => c.Occurrences).ThenBy(c => c.Term, StringComparer.Ordinal).Take(limit).ToArray());
    }

    private static string Sound(string value)
    {
        var result = new StringBuilder();
        foreach (var c in value.ToLowerInvariant())
            result.Append(c switch
            {
                'а' => "a",
                'б' => "b",
                'в' => "v",
                'г' => "g",
                'д' => "d",
                'е' or 'э' => "e",
                'ё' => "yo",
                'ж' => "zh",
                'з' => "z",
                'и' or 'й' or 'ы' => "i",
                'к' => "k",
                'л' => "l",
                'м' => "m",
                'н' => "n",
                'о' => "o",
                'п' => "p",
                'р' => "r",
                'с' => "s",
                'т' => "t",
                'у' => "u",
                'ф' => "f",
                'х' => "h",
                'ц' => "ts",
                'ч' => "ch",
                'ш' or 'щ' => "sh",
                'ю' => "yu",
                'я' => "ya",
                'ь' or 'ъ' => "",
                _ => char.IsAsciiLetter(c) ? c.ToString() : ""
            });
        var text = result.ToString().Replace("ph", "f").Replace("ck", "k").Replace("th", "t")
            .Replace("tion", "shn").Replace("sion", "shn").Replace("qu", "kv").Replace("x", "ks")
            .Replace("w", "v").Replace("y", "i");
        text = Regex.Replace(text, "c(?=[eiy])", "s");
        text = Regex.Replace(text, "c(?!h)", "k");
        text = text.Replace("j", "dzh").Replace("zh", "z").Replace("ch", "č").Replace("sh", "š")
            .Replace("ts", "s").Replace('z', 's');
        return Regex.Replace(text, @"(.)\1+", "$1");
    }

    private static string Skeleton(string sound) => Regex.Replace(sound, "[aeiou]", "");

    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var next = new int[b.Length + 1];
        for (var i = 0; i < a.Length; i++)
        {
            next[0] = i + 1;
            for (var j = 0; j < b.Length; j++)
                next[j + 1] = Math.Min(Math.Min(next[j] + 1, previous[j + 1] + 1),
                    previous[j] + (a[i] == b[j] ? 0 : 1));
            (previous, next) = (next, previous);
        }
        return previous[b.Length];
    }

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9+#.]*(?<!\.)")]
    private static partial Regex LatinWord();
    [GeneratedRegex(@"[а-яё]+")]
    private static partial Regex RussianWord();
}
