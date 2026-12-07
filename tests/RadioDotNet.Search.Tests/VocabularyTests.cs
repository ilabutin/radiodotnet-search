namespace RadioDotNet.Search.Tests;

public sealed class VocabularyTests
{
    [Fact]
    public void FindsTransliterationsAndCompoundsWithEvidence()
    {
        var episodes = Enumerable.Range(1, 3).Select(i => new Episode(i, "Rider and Visual Studio")
        {
            Video = "https://www.youtube.com/watch?v=example",
            Topics = [new(10, "Rider and Visual Studio", [])],
            Segments = [new(20, 30, "", "В райдере и вижуал студио появились изменения"),
                        new(40, 50, "", "Райдер и вижуал студио работают")]
        }).ToArray();
        var report = VocabularyAnalyzer.Analyze(episodes);
        Assert.Equal(3, report.Episodes);
        Assert.Equal(6, report.Segments);
        var rider = Assert.Single(report.Candidates, c => c.Term == "Rider");
        Assert.Equal(6, rider.Occurrences);
        Assert.Equal(3, rider.Episodes);
        Assert.Equal(3, rider.SharedTopics);
        Assert.Equal(20, rider.Examples[0].Start);
        Assert.Contains("t=20", rider.Examples[0].Video);
        Assert.Contains(report.Candidates, c => c.Term == "Visual Studio" && c.Variant.Contains("студио"));
    }

    [Fact]
    public void RequiresContextOverlapAndDoesNotChangeNormalizer()
    {
        var before = TextNormalizer.Normalize("райдер");
        var episodes = Enumerable.Range(1, 3).Select(i => new Episode(i, "Rider")
        {
            Topics = [new(10, "Rider", []), new(100, "Другие темы", [])],
            Segments = [new(120, 130, "", "Райдер")]
        }).ToArray();
        Assert.DoesNotContain(VocabularyAnalyzer.Analyze(episodes).Candidates, c => c.Term == "Rider");
        Assert.Equal(before, TextNormalizer.Normalize("райдер"));
    }
}
