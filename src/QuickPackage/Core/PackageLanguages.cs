namespace QuickPackage.Core;

/// <summary>
/// Recognizes packages that belong to a programming-language ecosystem.
///
/// Arch repositories have no language field, so this deliberately uses only
/// the packaging conventions that name language packages with a prefix
/// (<c>python-</c>, <c>haskell-</c>, <c>perl-</c>, …). It identifies language
/// packages, not the implementation language of applications: yt-dlp is
/// written in Python but is an application, so it stays untagged.
///
/// The derived tags are never written to the user tag store. They are
/// recomputed from the package name, so they cannot go stale.
/// </summary>
public static class PackageLanguages
{
    /// <summary>Reserved tag prefix; user tags never start with a NUL character.</summary>
    public const string TagPrefix = "\u0000lang:";

    public sealed record Definition(
        string Id, string Label, string[] Prefixes, string[] ExactNames);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new("python", "Python", ["python-"], ["python"]),
        new("haskell", "Haskell", ["haskell-"], ["ghc", "ghc-libs", "ghc-static"]),
        new("perl", "Perl", ["perl-"], ["perl"]),
        new("ruby", "Ruby", ["ruby-"], ["ruby"]),
        new("nodejs", "Node.js", ["nodejs-"], ["nodejs"]),
        new("php", "PHP", ["php-"], ["php"]),
        new("lua", "Lua", ["lua-"], ["lua", "luajit"]),
        new("java", "Java", ["java-", "jre-", "jdk-"], []),
        new("r", "R", ["r-"], ["r"]),
        new("texlive", "TeX Live", ["texlive-"], []),
        new("ocaml", "OCaml", ["ocaml-"], ["ocaml"]),
        new("erlang", "Erlang", ["erlang-"], ["erlang"]),
        new("rust", "Rust", ["rust-"], ["rust"]),
        new("dotnet", ".NET", ["dotnet-"], []),
        new("go", "Go", ["golang-"], ["go"]),
        new("crystal", "Crystal", ["crystal-"], ["crystal"]),
    ];

    /// <summary>Returns the reserved language tag for a package name, if any.</summary>
    public static string? TagFor(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        foreach (var definition in All)
        {
            foreach (var prefix in definition.Prefixes)
            {
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                    return TagPrefix + definition.Id;
            }
            foreach (var exact in definition.ExactNames)
            {
                if (string.Equals(name, exact, StringComparison.Ordinal))
                    return TagPrefix + definition.Id;
            }
        }
        return null;
    }

    public static bool IsLanguageTag(string tag)
        => tag.StartsWith(TagPrefix, StringComparison.Ordinal);

    public static string? LabelFor(string tag)
    {
        if (!IsLanguageTag(tag))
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
