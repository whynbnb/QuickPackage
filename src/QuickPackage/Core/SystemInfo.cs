namespace QuickPackage.Core;

/// <summary>
/// Facts about the running Linux distribution.
///
/// Package managers are shared by whole families: Arch, Manjaro, CachyOS,
/// EndeavourOS and Artix all use pacman, while Debian, Ubuntu, Linux Mint,
/// Pop!_OS, Kali and their derivatives all use dpkg/APT. Checking the
/// distribution family avoids an executable name collision selecting the
/// wrong backend; Debian, for example, packages an unrelated ncurses game
/// whose binary is also called <c>pacman</c>.
/// </summary>
public static class SystemInfo
{
    private static readonly Lazy<(string Id, string IdLike)> Release = new(ReadOsRelease);

    /// <summary>The <c>ID</c> field from os-release (for example "arch" or "ubuntu").</summary>
    public static string Id => Release.Value.Id;

    /// <summary>The <c>ID_LIKE</c> field from os-release (for example "arch" or "ubuntu debian").</summary>
    public static string IdLike => Release.Value.IdLike;

    /// <summary>True only on Arch Linux itself, not on its derivatives.</summary>
    public static bool IsArch => Id.Equals("arch", StringComparison.OrdinalIgnoreCase);

    /// <summary>True on Arch Linux and on derivatives such as Manjaro or CachyOS.</summary>
    public static bool IsArchFamily =>
        Id.Equals("arch", StringComparison.OrdinalIgnoreCase)
        || HasWord(IdLike, "arch");

    /// <summary>True on Debian, Ubuntu, Linux Mint and their derivatives.</summary>
    public static bool IsDebianFamily =>
        Id.Equals("debian", StringComparison.OrdinalIgnoreCase)
        || Id.Equals("ubuntu", StringComparison.OrdinalIgnoreCase)
        || HasWord(IdLike, "debian")
        || HasWord(IdLike, "ubuntu");

    /// <summary>
    /// The real Arch package manager, not merely an executable with that name.
    /// The ALPM database and configuration make the distinction reliable.
    /// </summary>
    public static bool HasPacmanManager =>
        CommandRunner.HasExecutable("pacman")
        && File.Exists("/etc/pacman.conf")
        && Directory.Exists("/var/lib/pacman");

    /// <summary>The apt-get/apt executables, regardless of the package format.</summary>
    public static bool HasAptTools =>
        CommandRunner.HasExecutable("apt-get") || CommandRunner.HasExecutable("apt");

    /// <summary>
    /// The dpkg-based APT stack. apt-rpm distributions ship apt-get without
    /// dpkg, and none of this application's APT queries or operations would
    /// work there.
    /// </summary>
    public static bool HasAptManager =>
        HasAptTools
        && CommandRunner.HasExecutable("dpkg")
        && CommandRunner.HasExecutable("dpkg-query")
        && File.Exists("/var/lib/dpkg/status");

    /// <summary>
    /// Whether the configured mirrorlist points at the Arch Linux repository
    /// mirrors. The mirror status feed only describes those. Derivatives such
    /// as Manjaro and CachyOS maintain their own mirror sets, so opening an
    /// empty status window would be misleading.
    /// </summary>
    public static bool UsesArchMirrors
    {
        get
        {
            try
            {
                const string path = "/etc/pacman.d/mirrorlist";
                if (!File.Exists(path))
                    return false;
                foreach (var rawLine in File.ReadLines(path))
                {
                    var line = rawLine.Trim();
                    if (!line.StartsWith("Server", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var separator = line.IndexOf('=');
                    if (separator < 0)
                        continue;
                    var url = line[(separator + 1)..].Trim();
                    // CachyOS re-hosts Arch under an "archlinux.cachyos.org"
                    // URL that is not part of the official Arch status feed.
                    if (url.Contains("cachyos", StringComparison.OrdinalIgnoreCase))
                        continue;
                    // Arch's default mirrorlist also contains
                    // geo.mirror.pkgbuild.com, whose URL does not spell out
                    // "archlinux".
                    if (url.Contains("archlinux", StringComparison.OrdinalIgnoreCase)
                        || url.Contains("pkgbuild.com", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // An unreadable mirrorlist means the status feed has nothing
                // to match against.
            }
            return false;
        }
    }

    private static bool HasWord(string value, string word)
        => value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token.Equals(word, StringComparison.OrdinalIgnoreCase));

    private static (string Id, string IdLike) ReadOsRelease()
    {
        foreach (var path in new[] { "/etc/os-release", "/usr/lib/os-release" })
        {
            try
            {
                if (!File.Exists(path))
                    continue;
                var id = string.Empty;
                var idLike = string.Empty;
                foreach (var rawLine in File.ReadLines(path))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == '#')
                        continue;
                    var separator = line.IndexOf('=');
                    if (separator <= 0)
                        continue;
                    var key = line[..separator];
                    var value = Unquote(line[(separator + 1)..].Trim());
                    if (key == "ID")
                        id = value;
                    else if (key == "ID_LIKE")
                        idLike = value;
                }
                if (id.Length > 0 || idLike.Length > 0)
                    return (id, idLike);
            }
            catch
            {
                // Fall through to the other os-release location.
            }
        }
        return (string.Empty, string.Empty);
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"')
                || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }
        return value;
    }
}
