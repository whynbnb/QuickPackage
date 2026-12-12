namespace QuickPackage.Core;

/// <summary>
/// Stable application identity and the XDG directories derived from it.
/// The identity is also used for the desktop entry, AppStream metadata and
/// the Wayland application id.
/// </summary>
public static class AppInfo
{
    public const string Id = "me.whynbnb.QuickPackage";
    public const string ProductName = "QuickPackage";

    public static string ConfigHome
    {
        get
        {
            var value = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrEmpty(value))
                return value;
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config");
        }
    }

    public static string DataHome
    {
        get
        {
            var value = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrEmpty(value))
                return value;
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "share");
        }
    }

    public static string ConfigDirectory => Path.Combine(ConfigHome, Id);

    public static string DataDirectory => Path.Combine(DataHome, Id);
}
