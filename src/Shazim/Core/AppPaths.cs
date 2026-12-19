namespace Shazim.Core;

/// <summary>
/// Where Shazim keeps its data: %LOCALAPPDATA%\Shazim, or the folder named by the
/// SHAZIM_DATA_DIR environment variable (portable use, demos, tests).
/// </summary>
public static class AppPaths
{
    public const string AppName = "Shazim";
    private const string LegacyFolder = "ShazamDesktop";

    /// <summary>Marker file next to Shazim.exe that turns on portable mode (the .zip ships with it).</summary>
    public const string PortableMarker = "portable.txt";

    /// <summary>The folder of the running Shazim.exe.</summary>
    public static string AppDirectory { get; } =
        Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory) ?? AppContext.BaseDirectory;

    /// <summary>
    /// Portable mode: a "portable.txt" file sits next to Shazim.exe. Settings, library, cache and
    /// downloaded songs then stay in that folder ("Data", "Music"), so it can be moved or carried.
    /// </summary>
    public static bool IsPortable { get; } =
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAZIM_DATA_DIR")) &&
        File.Exists(Path.Combine(AppDirectory, PortableMarker));

    public static bool IsCustomDataDirectory { get; } =
        IsPortable || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAZIM_DATA_DIR"));

    public static string DataDirectory { get; } = IsPortable
        ? Path.Combine(AppDirectory, "Data")
        : IsCustomDataDirectory
            ? Path.GetFullPath(Environment.GetEnvironmentVariable("SHAZIM_DATA_DIR")!)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    /// <summary>Names a data folder the same way in every process (string.GetHashCode changes at each launch).</summary>
    public static string InstanceKey(string directory) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            Path.TrimEndingDirectorySeparator(directory).ToLowerInvariant())))[..16];

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");
    public static string ArtDirectory => Path.Combine(DataDirectory, "art");
    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string DatabaseFile => Path.Combine(DataDirectory, "shazim.db");

    /// <summary>
    /// Moves the data of the former "Shazam Desktop" name to the new folder, once.
    /// </summary>
    public static void MigrateLegacyData()
    {
        if (IsCustomDataDirectory) return;
        try
        {
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyFolder);
            if (!Directory.Exists(legacy) || Directory.Exists(DataDirectory)) return;

            Directory.Move(legacy, DataDirectory);
            var oldDb = Path.Combine(DataDirectory, "shazam.db");
            if (File.Exists(oldDb) && !File.Exists(DatabaseFile))
            {
                File.Move(oldDb, DatabaseFile);
                foreach (var suffix in new[] { "-wal", "-shm" })
                    if (File.Exists(oldDb + suffix)) File.Move(oldDb + suffix, DatabaseFile + suffix);
            }
        }
        catch
        {
            // Another process holds the files: start fresh rather than fail.
        }
    }
}
