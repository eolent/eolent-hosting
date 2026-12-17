using System;

namespace EolentHosting.Operator.Source;

/// <summary>The hidden metadata files that the Mac's tar adds next to each file (<c>._name</c>): no part of a source, and a <c>._App.csproj</c> would be a second project to the build. A source file of that name is dropped too, which is accepted.</summary>
internal static class AppleDouble
{
    /// <summary>Whether the last segment of the path (or the file name) starts with <c>._</c>.</summary>
    public static bool IsName(string pathOrName)
    {
        ArgumentNullException.ThrowIfNull(pathOrName);
        var cut = pathOrName.LastIndexOfAny(['/', '\\']);
        return pathOrName.AsSpan(cut + 1).StartsWith("._", StringComparison.Ordinal);
    }
}
