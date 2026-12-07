using System.Security.Cryptography;

namespace RadioDotNet.Search;

public sealed class SearchSessionCache(int capacity = 500, TimeSpan? ttl = null)
{
    private sealed record Entry(long Owner, long Chat, DateTimeOffset Expires, SearchResult Result);
    private readonly Dictionary<string, Entry> entries = [];
    private readonly Dictionary<long, DateTimeOffset> recent = [];
    private readonly TimeSpan lifetime = ttl ?? TimeSpan.FromMinutes(30);

    public bool Allow(long owner)
    {
        var now = DateTimeOffset.UtcNow;
        var allowed = !recent.TryGetValue(owner, out var previous) || now - previous >= TimeSpan.FromSeconds(1);
        recent[owner] = now;
        if (recent.Count > capacity * 2) recent.Remove(recent.MinBy(kv => kv.Value).Key);
        return allowed;
    }

    public string Put(long owner, long chat, SearchResult result)
    {
        var key = RandomNumberGenerator.GetHexString(12);
        entries.Add(key, new Entry(owner, chat, DateTimeOffset.UtcNow + lifetime, result));
        while (entries.Count > capacity) entries.Remove(entries.MinBy(kv => kv.Value.Expires).Key);
        return key;
    }

    public SearchResult? Get(string key, long owner, long chat)
    {
        if (!entries.TryGetValue(key, out var entry)) return null;
        if (entry.Expires < DateTimeOffset.UtcNow)
        {
            entries.Remove(key);
            return null;
        }
        return entry.Owner == owner && entry.Chat == chat ? entry.Result : null;
    }
}
