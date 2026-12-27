namespace QuickPackage.Core;

/// <summary>
/// Recognizes packages that belong to a programming-language ecosystem.
///
/// Arch repositories have no language field, so this deliberately uses only
/// the packaging conventions that name language packages with a prefix
/// (<c>python-</c>, <c>haskell-</c>, …). It identifies language packages, not
/// the implementation language of applications: yt-dlp is written in Python
/// but is an application, so it stays untagged. Runtime packages themselves
/// (<c>python</c>, <c>perl</c>, <c>ruby</c>, …) are not language packages and
/// are never matched.
///
/// A prefix is only listed here when it covers a large enough part of the
/// repositories to be worth a filter entry. Counts at the time of writing
/// (core + extra): python- 2256, haskell- 1197, perl- 649, ruby- 452.
/// Smaller ecosystems (lua- 61, php- 48, texlive-, ocaml-, erlang-, java-,
/// dotnet-, rust-, nodejs-, r-, crystal-, golang-) are intentionally omitted.
///
/// The derived tags are never written to the user tag store. They are
/// recomputed from the package name, so they cannot go stale.
/// </summary>
public static class PackageLanguages
{
    /// <summary>Reserved tag prefix; user tags never start with a NUL character.</summary>
    public const string TagPrefix = "\u0000lang:";

    public sealed record Definition(string Id, string Label, string Prefix);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new("python", "Python", "python-"),
        new("haskell", "Haskell", "haskell-"),
        new("perl", "Perl", "perl-"),
        new("ruby", "Ruby", "ruby-"),
    ];

    /// <summary>Returns the reserved language tag for a package name, if any.</summary>
    public static string? TagFor(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        foreach (var definition in All)
        {
            if (name.StartsWith(definition.Prefix, StringComparison.Ordinal))
                return TagPrefix + definition.Id;
        }
        return null;
    }

    public static bool IsLanguageTag(string tag)
    {
        if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal))
            return false;
        var id = tag[TagPrefix.Length..];
        foreach (var definition in All)
        {
            if (string.Equals(definition.Id, id, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static string? LabelFor(string tag)
    {
        if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal))
            return null;
        var id = tag[TagPrefix.Length..];
        foreach (var definition in All)
        {
            if (string.Equals(definition.Id, id, StringComparison.Ordinal))
                return definition.Label;
        }
        return null;
    }
}
