namespace BeharDB.Storage;

/// <summary>Per-user locations for settings, history and the metadata cache.</summary>
public static class AppPaths
{
    /// <summary>
    /// %APPDATA%\BeharDB on Windows, ~/Library/Application Support/BeharDB on macOS,
    /// and ~/.config/BeharDB (or $XDG_CONFIG_HOME/BeharDB) on Linux.
    /// </summary>
    public static string DataDirectory { get; } = Path.Combine(
        OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BeharDB");

    public static string EnsureDataDirectory()
    {
        Directory.CreateDirectory(DataDirectory);
        return DataDirectory;
    }
}
