namespace RadioDotNet.Search.Tests;

public sealed class SearchTests(ArchiveFixture fixture) : IClassFixture<ArchiveFixture>
{
    [Fact]
    public void RussianInflectionFindsSpokenTimeAndTopic()
    {
        var hit = fixture.Engine.Search("сборщик мусора").Hits[0];
        Assert.Equal(1, hit.Number);
        var moment = Assert.Single(hit.Moments);
        Assert.Contains(moment.Start, new double?[] { 65, 90 });
        Assert.False(moment.MetadataOnly);
        Assert.Equal("Сборщик мусора", moment.Subject);
        Assert.Equal(["https://example.org/gc"], moment.Links);
    }

    [Fact]
    public void WorksWithMissingMetadataAndMissingTranscript()
    {
        var hits = fixture.Engine.Search("Native AOT").Hits.ToDictionary(h => h.Number);
        Assert.Equal(new[] { 1, 2, 3 }, hits.Keys.Order());
        Assert.True(hits[2].Moments[0].MetadataOnly);
        Assert.Equal(30, hits[2].Moments[0].Start);
        Assert.False(hits[3].Moments[0].MetadataOnly);
        Assert.Empty(hits[3].Moments[0].Subject);
        Assert.Empty(hits[3].Home);
    }

    [Theory]
    [InlineData("C#", 1)]
    [InlineData("си шарп", 1)]
    [InlineData("C++", 4)]
    [InlineData("F#", 4)]
    [InlineData("дотнет", 1)]
    [InlineData("BenchmarkDotNet", 1)]
    public void TechnicalNamesAndAliases(string query, int number) =>
        Assert.Equal(number, fixture.Engine.Search(query).Hits[0].Number);

    [Theory]
    [InlineData("benchmark dotnet", "BenchmarkDotNet")]
    [InlineData("Benchmark.net", "Бенчмаркдотнет")]
    [InlineData("бенчмарк дотнетом", "BenchmarkDotNet")]
    [InlineData("Public API Generator", "PublicApiGenerator")]
    public void CommonWhisperVariantsNormalizeEqually(string left, string right) =>
        Assert.Equal(TextNormalizer.Normalize(left), TextNormalizer.Normalize(right));

    [Theory]
    [InlineData("финалайзер")]
    [InlineData("финалайзерами")]
    [InlineData("файналайзера")]
    [InlineData("финализаторов")]
    [InlineData("finalizers")]
    [InlineData("Finaliser")]
    public void FinalizerVariantsHaveTheSameNormalizedForm(string query) =>
        Assert.Equal(TextNormalizer.Normalize("finalizer"), TextNormalizer.Normalize(query));

    [Fact]
    public void FinalizerSynonymsProduceIdenticalEpisodesRankingAndTimestamps()
    {
        var path = Path.Combine(fixture.Directory, "synonyms.sqlite3");
        SearchIndex.Build([
            new Episode(1, "Finalizer queue") { Segments = [new(10, 20, "", "The finalizer releases resources")] },
            new Episode(2, "Управление памятью") { Segments = [new(100, 110, "", "Поговорим о финалайзерах")] },
            new Episode(3, "Темы") { Topics = [new(180, "Очередь финализаторов", [])] }
        ], path);
        var engine = new SearchEngine(path);
        var expected = engine.Search("finalizer");
        Assert.Equal(3, expected.Hits.Length);
        foreach (var query in new[] { "финалайзер", "финалайзерами", "финализатор", "finalizers" })
        {
            var actual = engine.Search(query);
            Assert.Equal(expected.Hits.Select(h => (h.Number, h.Score)), actual.Hits.Select(h => (h.Number, h.Score)));
            Assert.Equal(expected.Hits.SelectMany(h => h.Moments), actual.Hits.SelectMany(h => h.Moments),
                new MomentComparer());
        }
        Assert.Contains("<b>финалайзерах</b>", System.Net.WebUtility.HtmlDecode(
            ResultRenderer.Excerpt("Поговорим о финалайзерах", "finalizer", 100)));
        Assert.NotEqual(TextNormalizer.Normalize("finalizer"), TextNormalizer.Normalize("финальный"));
    }

    private sealed class MomentComparer : IEqualityComparer<Moment>
    {
        public bool Equals(Moment? a, Moment? b) => a is not null && b is not null
            && a.Start == b.Start && a.End == b.End && a.Subject == b.Subject && a.Excerpt == b.Excerpt
            && a.MetadataOnly == b.MetadataOnly && a.Score == b.Score && a.Links.SequenceEqual(b.Links);
        public int GetHashCode(Moment moment) => HashCode.Combine(moment.Start, moment.End, moment.Subject);
    }

    [Fact]
    public void UserInputCannotInjectFtsOperators() =>
        Assert.Empty(fixture.Engine.Search("\" OR body:NEAR(nothing)").Hits);

    [Fact]
    public void FallbackIsMarkedAndStrictMatchesComeFirst()
    {
        var result = fixture.Engine.Search("Native AOT память");
        Assert.True(result.Expanded);
        Assert.Equal(1, result.Hits[0].Number);
        Assert.True(result.Hits.All(h => h.PartialMatch));
        var strict = fixture.Engine.Search("Native AOT компиляция");
        Assert.False(strict.Hits[0].PartialMatch);
        Assert.All(strict.Hits.Skip(1), hit => Assert.True(hit.PartialMatch));
    }

    [Fact]
    public void TitleMatchDoesNotInventSpokenTime()
    {
        var moment = fixture.Engine.Search("Оптимизация приложений").Hits[0].Moments[0];
        Assert.True(moment.MetadataOnly);
        Assert.Null(moment.Start);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?!")]
    public void EmptyQueriesAreRejected(string query) =>
        Assert.Throws<ArgumentException>(() => fixture.Engine.Search(query));

    [Fact]
    public void ManyMatchesInOneEpisodeDoNotCrowdOutOtherEpisodes()
    {
        var path = Path.Combine(fixture.Directory, "many.sqlite3");
        Episode[] episodes = [new(0, "Длинный")
        {
            Segments = Enumerable.Range(0, 100).Select(i => new Segment(i * 60, i * 60 + 10, "", "Redis")).ToArray()
        }, .. Enumerable.Range(1, 10).Select(i => new Episode(i, "Короткий")
        {
            Segments = [new(20, 25, "", "Redis")]
        })];
        SearchIndex.Build(episodes, path);
        var result = new SearchEngine(path).Search("Redis");
        Assert.Equal(10, result.Hits.Length);
        Assert.All(result.Hits, hit => Assert.InRange(hit.Moments.Length, 1, 2));
    }
}
