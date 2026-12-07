namespace RadioDotNet.Search;

public sealed record Topic(double Start, string Subject, string[] Links);
public sealed record Segment(double Start, double End, string Speaker, string Text);

public sealed record Episode(int Number, string Title)
{
    public string Date { get; init; } = "";
    public string Home { get; init; } = "";
    public string Video { get; init; } = "";
    public string Audio { get; init; } = "";
    public string Description { get; init; } = "";
    public bool HasMetadata { get; init; }
    public Topic[] Topics { get; init; } = [];
    public Segment[] Segments { get; init; } = [];
}

public sealed record Moment(
    double? Start, double? End, string Subject, string[] Links, string Excerpt,
    bool MetadataOnly, double Score);

public sealed record SearchHit(
    int Number, string Title, string Date, string Home, string Video,
    Moment[] Moments, double Score, bool PartialMatch);

public sealed record SearchResult(string Query, SearchHit[] Hits, bool Expanded = false);
public sealed record UpdateSummary(
    bool Changed, int Episodes = 0, int Transcripts = 0, int Descriptions = 0,
    int Segments = 0, int[]? WithoutDescription = null, int[]? WithoutTranscript = null);
