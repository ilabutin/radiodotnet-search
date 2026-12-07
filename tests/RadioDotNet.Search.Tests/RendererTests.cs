using System.Net;
using System.Text.RegularExpressions;

namespace RadioDotNet.Search.Tests;

public sealed class RendererTests(ArchiveFixture fixture) : IClassFixture<ArchiveFixture>
{
    [Fact]
    public void EscapesUntrustedInputAndRejectsUnsafeUrls()
    {
        var source = fixture.Engine.Search("Native AOT");
        var result = source with
        {
            Query = "<script>&\"",
            Hits = [source.Hits[0] with { Title = "<b>untrusted</b>" }]
        };
        var rendered = ResultRenderer.Page(result);
        Assert.DoesNotContain("<script>", rendered);
        Assert.Contains("&lt;b&gt;untrusted&lt;/b&gt;", rendered);
        Assert.Equal("test", ResultRenderer.Link("javascript:alert(1)", "test"));
    }

    [Fact]
    public void VideoLinkPreservesVideoAndReplacesTime()
    {
        var url = ResultRenderer.VideoAt("https://www.youtube.com/watch?v=test&t=80", 65);
        Assert.Contains("v=test", url);
        Assert.Contains("t=60", url);
        Assert.DoesNotContain("t=80", url);
        Assert.Equal("1:02:03", ResultRenderer.Timestamp(3723.9));
        Assert.Equal("1:05", ResultRenderer.Timestamp(65.5));
    }

    [Fact]
    public void FullPageFitsTelegramLimitWithLongFieldsAndEmoji()
    {
        var moment = new Moment(3600, 3610, string.Concat(Enumerable.Repeat("Очень длинная тема 🦊 ", 30)),
            Enumerable.Repeat("https://example.org/" + new string('x', 1000), 4).ToArray(),
            string.Concat(Enumerable.Repeat("Очень длинная цитата <&> 🦊 ", 100)), false, 1);
        var result = new SearchResult(string.Concat(Enumerable.Repeat("запрос ", 20)),
            Enumerable.Range(0, 10).Select(i => new SearchHit(i,
                string.Concat(Enumerable.Repeat("Длинное название 🦊 ", 30)), "2024-01-01",
                "https://example.org/", "https://www.youtube.com/watch?v=test", [moment, moment], 1, true)).ToArray(), true);
        var visible = WebUtility.HtmlDecode(Regex.Replace(ResultRenderer.Page(result), "<[^>]*>", ""));
        Assert.True(visible.Length <= 4096, $"Page length: {visible.Length}");
    }

    [Fact]
    public void ExcerptCentersOnAndHighlightsMatchingText()
    {
        var excerpt = ResultRenderer.Excerpt(new string('x', 300) + " Сборщикам мусора нужна память", "сборщик", 100);
        Assert.Contains("<b>Сборщикам</b>", WebUtility.HtmlDecode(excerpt));
        Assert.True(WebUtility.HtmlDecode(Regex.Replace(excerpt, "<[^>]*>", "")).Length <= 100);
    }
}
