namespace RadioDotNet.Search.Tests;

public sealed class SessionTests
{
    [Fact]
    public void PaginationChecksOwnerChatAndCapacity()
    {
        var cache = new SearchSessionCache(1);
        var result = new SearchResult("test", []);
        var key = cache.Put(1, 10, result);
        Assert.Same(result, cache.Get(key, 1, 10));
        Assert.Null(cache.Get(key, 2, 10));
        Assert.Null(cache.Get(key, 1, 11));
        Assert.True(cache.Allow(1));
        Assert.False(cache.Allow(1));
        cache.Put(2, 20, result);
        Assert.Null(cache.Get(key, 1, 10));
        var expired = new SearchSessionCache(ttl: TimeSpan.FromSeconds(-1));
        Assert.Null(expired.Get(expired.Put(1, 1, result), 1, 1));
    }

    [Fact]
    public void NavigationHasOnlyAvailablePages()
    {
        Assert.Null(BotWorker.Keyboard("key", 0, 5));
        Assert.Equal("page:key:1", BotWorker.Keyboard("key", 0, 10)!.InlineKeyboard.Single().Single().CallbackData);
        Assert.Equal("page:key:0", BotWorker.Keyboard("key", 1, 10)!.InlineKeyboard.Single().Single().CallbackData);
    }
}
