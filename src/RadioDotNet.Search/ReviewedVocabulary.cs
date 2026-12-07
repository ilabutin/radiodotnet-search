using System.Text.Json;

namespace RadioDotNet.Search;

internal sealed record ReviewedPair(string Term, string Variant, string Decision);

internal static class ReviewedVocabulary
{
    public static IReadOnlyList<ReviewedPair> Pairs { get; } = Load();

    private static ReviewedPair[] Load()
    {
        using var stream = typeof(ReviewedVocabulary).Assembly.GetManifestResourceStream(
            "RadioDotNet.Search.ReviewedVocabulary.json")
            ?? throw new InvalidDataException("Missing reviewed vocabulary");
        var pairs = JsonSerializer.Deserialize<ReviewedPair[]>(stream)
            ?? throw new InvalidDataException("Invalid reviewed vocabulary");
        if (pairs.Any(p => string.IsNullOrWhiteSpace(p.Term) || string.IsNullOrWhiteSpace(p.Variant)
                           || p.Decision is not ("add" or "reject" or "pending")))
            throw new InvalidDataException("Invalid vocabulary decision");
        return pairs;
    }
}
