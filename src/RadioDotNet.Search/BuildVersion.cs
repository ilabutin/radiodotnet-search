using System.Reflection;
using System.Text.RegularExpressions;

namespace RadioDotNet.Search;

internal static partial class BuildVersion
{
    public static string Commit => ExtractCommit(typeof(BuildVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    internal static string ExtractCommit(string? informationalVersion)
    {
        var suffix = informationalVersion?.Split('+', 2).ElementAtOrDefault(1)?.Split('.')[0];
        return suffix is not null && GitCommit().IsMatch(suffix) ? suffix.ToLowerInvariant() : "unknown";
    }

    [GeneratedRegex(@"\A[0-9a-fA-F]{7,64}\z")]
    private static partial Regex GitCommit();
}
