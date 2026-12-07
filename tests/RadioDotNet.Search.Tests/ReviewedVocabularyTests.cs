namespace RadioDotNet.Search.Tests;

public sealed class ReviewedVocabularyTests
{
    public static TheoryData<string, string> Approved => Pairs("add");
    public static TheoryData<string, string> Rejected => Pairs("reject");

    private static TheoryData<string, string> Pairs(string decision)
    {
        var data = new TheoryData<string, string>();
        foreach (var pair in ReviewedVocabulary.Pairs.Where(p => p.Decision == decision))
            data.Add(pair.Term, pair.Variant);
        return data;
    }

    [Theory]
    [MemberData(nameof(Approved))]
    public void ApprovedPairsNormalizeEqually(string term, string variant) =>
        Assert.Equal(TextNormalizer.Normalize(term), TextNormalizer.Normalize(variant));

    [Theory]
    [MemberData(nameof(Rejected))]
    public void RejectedPairsRemainDistinct(string term, string variant) =>
        Assert.NotEqual(TextNormalizer.Normalize(term), TextNormalizer.Normalize(variant));

    [Theory]
    [InlineData("Docker", "докерами")]
    [InlineData("Rider", "райдера")]
    [InlineData("Microsoft", "майкрософтов")]
    [InlineData("ReSharper", "решаперов")]
    [InlineData("dotnet", "дотнету")]
    [InlineData("Visual Studio", "визуал студии")]
    public void ReviewedVariantsCoverRussianInflections(string term, string variant) =>
        Assert.Equal(TextNormalizer.Normalize(term), TextNormalizer.Normalize(variant));

    [Fact]
    public void PhraseRuleDoesNotApplyToUnrelatedStudioOrSeparateWords()
    {
        Assert.NotEqual(TextNormalizer.Normalize("studio"), TextNormalizer.Normalize("студии"));
        Assert.NotEqual(TextNormalizer.Normalize("Visual Studio"), TextNormalizer.Normalize("визуал другая студия"));
    }

    [Fact]
    public void PhraseSearchFindsBothLanguagesAndHighlightsTheWholePhrase()
    {
        using var fixture = new ArchiveFixture();
        var path = Path.Combine(fixture.Directory, "phrases.sqlite3");
        SearchIndex.Build([
            new Episode(1, "Новости") { Segments = [new(10, 20, "", "В Visual Studio появилась новая функция")] },
            new Episode(2, "Новости") { Segments = [new(40, 50, "", "Обновление визуал студии")] },
            new Episode(3, "Новости") { Segments = [new(80, 90, "", "Визуал и студия по отдельности")] }
        ], path);
        var engine = new SearchEngine(path);
        Assert.Equal(new[] { 1, 2 }, engine.Search("визуал студия").Hits.Select(h => h.Number).Order());
        Assert.Equal(engine.Search("Visual Studio").Hits.Select(h => h.Number),
            engine.Search("визуал студии").Hits.Select(h => h.Number));
        var excerpt = ResultRenderer.Excerpt(new string('x', 250) + " Обновление визуал студии", "Visual Studio", 100);
        Assert.Contains("<b>визуал студии</b>", System.Net.WebUtility.HtmlDecode(excerpt));
    }
}
