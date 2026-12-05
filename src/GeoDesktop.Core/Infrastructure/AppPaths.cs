namespace GeoDesktop.Core.Infrastructure;

/// <summary>
/// Unica fonte di verità per i percorsi dell'applicazione portable.
/// Tutto vive sotto <see cref="BaseDirectory"/>: nessun accesso a registro o variabili globali.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        BaseDirectory = Path.GetFullPath(baseDirectory);
    }

    public static AppPaths FromAppBase() => new(AppContext.BaseDirectory);

    public string BaseDirectory { get; }
    public string RuntimeDirectory => Path.Combine(BaseDirectory, "runtime");
    public string RuntimeStagingDirectory => RuntimeDirectory + ".tmp";
    public string PythonExecutable => Path.Combine(RuntimeDirectory, "python.exe");
    public string SitePackagesDirectory => Path.Combine(RuntimeDirectory, "Lib", "site-packages");
    public string SupportScriptsDirectory => Path.Combine(RuntimeDirectory, "_geodesktop");
    public string ScriptsDirectory => Path.Combine(BaseDirectory, "scripts");
    public string LogsDirectory => Path.Combine(BaseDirectory, "logs");
    public string IconsDirectory => Path.Combine(BaseDirectory, "icons");
    public string TempDirectory => Path.Combine(BaseDirectory, "temp");
    public string ShortcutsFile => Path.Combine(BaseDirectory, "user_shortcuts.json");
    public string PackageMapFile => Path.Combine(BaseDirectory, "package_map.json");
    public string SettingsFile => Path.Combine(BaseDirectory, "settings.json");

    /// <summary>Risolve un percorso eventualmente relativo alla cartella dell'applicazione.</summary>
    public string ResolvePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(BaseDirectory, path));
    }

    /// <summary>Restituisce un percorso relativo se il file sta sotto la cartella dell'app, altrimenti quello assoluto.</summary>
    public string MakeRelative(string fullPath)
    {
        var full = Path.GetFullPath(fullPath);
        var prefix = BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(BaseDirectory, full)
            : full;
    }
}
