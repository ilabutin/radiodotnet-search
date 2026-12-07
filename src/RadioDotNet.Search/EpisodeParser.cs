using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace RadioDotNet.Search;

public static partial class EpisodeParser
{
    public static Episode Parse(int number, string? metadata, string? transcript)
    {
        var episode = new Episode(number, $"RadioDotNet №{number}");
        if (metadata is not null)
        {
            var parts = FrontMatter().Split(metadata.TrimStart('\uFEFF'), 3);
            if (parts.Length != 3 || !string.IsNullOrWhiteSpace(parts[0]))
                throw new FormatException($"Episode {number}: missing YAML front matter");
            var yaml = new YamlStream();
            yaml.Load(new StringReader(parts[1]));
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode data)
                throw new FormatException($"Episode {number}: invalid YAML");
            if (Value(data, "Number") != number.ToString(CultureInfo.InvariantCulture))
                throw new FormatException($"Episode {number}: mismatched number");
            var topics = new List<Topic>();
            if (data.Children.TryGetValue(new YamlScalarNode("Topics"), out var node)
                && node is YamlSequenceNode sequence)
            {
                foreach (var topic in sequence.Children.Cast<YamlMappingNode>())
                {
                    var links = topic.Children.TryGetValue(new YamlScalarNode("Links"), out var l)
                        && l is YamlSequenceNode ls
                        ? ls.Children.Select(x => ((YamlScalarNode)x).Value ?? "").ToArray() : [];
                    topics.Add(new Topic(Seconds(Value(topic, "Timestamp")), Value(topic, "Subject"), links));
                }
            }
            var date = Value(data, "PublishDate");
            episode = episode with
            {
                Title = Value(data, "Title") is { Length: > 0 } title ? title : episode.Title,
                Date = date.Length >= 10 ? date[..10] : date,
                Home = Value(data, "Home"),
                Video = Value(data, "Video"),
                Audio = Value(data, "Audio"),
                Description = parts[2].Trim(),
                Topics = topics.OrderBy(t => t.Start).ToArray(),
                HasMetadata = true
            };
        }
        var segments = new List<Segment>();
        if (transcript is not null)
        {
            var lines = transcript.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                // Known source artifacts: unknown speakers and stray division signs.
                var match = TranscriptLine().Match(lines[i].TrimStart('\uFEFF', '÷').TrimEnd('\r'));
                if (!match.Success)
                    throw new FormatException($"Episode {number}: malformed transcript line {i + 1}");
                var start = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var end = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                if (end < start)
                    throw new FormatException($"Episode {number}: reversed timestamps at line {i + 1}");
                segments.Add(new Segment(start, end, match.Groups[3].Value, match.Groups[4].Value));
            }
        }
        return episode with { Segments = segments.OrderBy(s => s.Start).ToArray() };
    }

    public static double Seconds(string value)
    {
        var parts = value.Split(':');
        if (parts.Length is < 1 or > 3) throw new FormatException("Invalid timestamp");
        double result = 0;
        foreach (var part in parts)
        {
            var component = double.Parse(part, CultureInfo.InvariantCulture);
            if (component < 0 || !double.IsFinite(component)) throw new FormatException("Invalid timestamp");
            result = result * 60 + component;
        }
        return result;
    }

    public static Topic? TopicAt(Topic[] topics, double start) =>
        topics.LastOrDefault(t => t.Start <= start);

    private static string Value(YamlMappingNode data, string name) =>
        data.Children.TryGetValue(new YamlScalarNode(name), out var value)
        && value is YamlScalarNode scalar ? scalar.Value ?? "" : "";

    [GeneratedRegex(@"^---\s*\r?$", RegexOptions.Multiline)]
    private static partial Regex FrontMatter();
    [GeneratedRegex("^\\s*(\\d+(?:\\.\\d+)?)\\s+(\\d+(?:\\.\\d+)?)\\s+(?:\"([^\"]*)\"|None|UNKNOWN|÷)\\s*(.*)$")]
    private static partial Regex TranscriptLine();
}
