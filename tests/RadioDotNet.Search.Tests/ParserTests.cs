namespace RadioDotNet.Search.Tests;

public sealed class ParserTests
{
    [Fact]
    public void HandlesSourceFormatsAndUnknownSpeakers()
    {
        var episode = EpisodeParser.Parse(7,
            "\uFEFF---\r\nNumber: 7\r\nTitle: Проверка\r\nTopics:\r\n  - Subject: Тема\r\n    Timestamp: 01:02:03\r\n---\r\nОписание",
            "1.25 2.50 \"Имя\" Текст\n3.00 4.00 None Ещё\n5 6 UNKNOWN Текст\n÷÷7 8 \"Имя\" Финал\n9 10 ÷ Неизвестный");
        Assert.Equal("Проверка", episode.Title);
        Assert.Equal("Описание", episode.Description);
        Assert.Equal(3723, episode.Topics[0].Start);
        Assert.Equal(5, episode.Segments.Length);
        Assert.Empty(episode.Segments[1].Speaker);
        Assert.Equal(90, EpisodeParser.Seconds("01:30"));
    }

    [Fact]
    public void RejectsMalformedInput()
    {
        Assert.Throws<FormatException>(() => EpisodeParser.Parse(1, "---\nNumber: 2\n---\n", null));
        Assert.Throws<FormatException>(() => EpisodeParser.Parse(1, null, "broken input"));
        Assert.Throws<FormatException>(() => EpisodeParser.Parse(1, null, "9 2 \"Имя\" Текст"));
    }

    [Fact]
    public void WindowsCoverAllSegmentsWithoutCrossingTopicBoundaries()
    {
        Topic[] topics = [new(20, "Первая", []), new(60, "Вторая", [])];
        Assert.Null(EpisodeParser.TopicAt(topics, 19));
        Assert.Equal(topics[0], EpisodeParser.TopicAt(topics, 20));
        Assert.Equal(topics[1], EpisodeParser.TopicAt(topics, 60));
        var episode = new Episode(1, "Выпуск")
        {
            Topics = topics,
            Segments = Enumerable.Range(0, 10).Select(i => new Segment(i * 10, i * 10 + 5, "", i.ToString())).ToArray()
        };
        var windows = SearchIndex.Windows(episode).ToArray();
        Assert.Equal(episode.Segments.Select(s => s.Start), windows.SelectMany(w => w.Segments).Select(s => s.Start).Distinct());
        foreach (var (segments, topic) in windows)
            Assert.All(segments, segment => Assert.Equal(topic, EpisodeParser.TopicAt(topics, segment.Start)));
    }
}
