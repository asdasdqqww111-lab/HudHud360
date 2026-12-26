namespace HudHud360.Engines.Platform;

/// <summary>
/// Physical layout of the platform data root:
/// {Root}/HudHud360.Platform.db, {Root}/Data/Systems/{SystemID}/..., {Root}/Logs, {Root}/Backups (deleted-system safety copies), {Root}/Temp.
/// Installed edition: %LOCALAPPDATA%\HudHud360. Portable edition: {exe folder}\HudHud360Data.
/// </summary>
public sealed class PlatformPaths(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public string PlatformDb => Path.Combine(Root, "HudHud360.Platform.db");
    public string Systems => Path.Combine(Root, "Data", "Systems");
    public string Logs => Path.Combine(Root, "Logs");
    public string Backups => Path.Combine(Root, "Backups");
    public string Temp => Path.Combine(Root, "Temp");
    public string KeyFile => Path.Combine(Root, "keys", "platform.key");
    public string SystemFolder(string systemId) => Path.Combine(Systems, systemId);

    public void EnsureCreated()
    {
        foreach (var d in new[] { Root, Systems, Logs, Backups, Temp }) Directory.CreateDirectory(d);
    }

    public static string DefaultInstalledRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HudHud360");

    public static string DefaultPortableRoot(string exeFolder) => Path.Combine(exeFolder, "HudHud360Data");
}
