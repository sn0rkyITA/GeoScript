namespace GeoDesktop.Core.Catalog;

/// <summary>Provenienza di uno script: catalogo predefinito (<c>scripts\</c>) oppure Cartella Utente.</summary>
public enum ScriptOrigin { Catalog, UserFolder }

/// <summary>Uno script del catalogo: una cartella con il suo entry-point.</summary>
/// <param name="Id">
/// Chiave stabile usata da shortcut e cache. Catalogo: nome della cartella. Cartella Utente: nome della cartella
/// preceduto da <see cref="ScriptFolderConventions.UserFolderIdPrefix"/>, così due cartelle omonime non collidono.
/// </param>
public sealed record ScriptInfo(
    string Id,
    string DisplayName,
    string Directory,
    string EntryPoint,
    string? IconPath,
    ScriptOrigin Origin = ScriptOrigin.Catalog,
    string? Section = null)
{
    /// <summary>
    /// True per gli script "singoli" della sezione speciale (ogni file .py è uno script a sé):
    /// <see cref="Directory"/> è la cartella della sezione, <see cref="EntryPoint"/> il singolo file.
    /// </summary>
    public bool IsSingleFile => Section is not null;
}

/// <summary>Regole di individuazione dell'entry-point e dell'icona di una cartella script.</summary>
public static class ScriptFolderConventions
{
    public const string UserFolderIdPrefix = "ext:";

    /// <summary>
    /// Nome (senza distinzione tra maiuscole e minuscole) della sottocartella speciale della Cartella Utente:
    /// ogni file .py al primo livello è uno script a sé. Mai trattata come script "a cartella".
    /// </summary>
    public const string UtilitySectionName = "Utility";

    private static readonly string[] IconNames = ["icona.png", "icona.ico", "icon.png", "icon.ico"];

    /// <summary>
    /// Ordine: &lt;cartella&gt;.py, main.py, __main__.py, unico .py presente. Null se assente o ambiguo.
    /// </summary>
    public static string? ResolveEntryPoint(string directory)
    {
        var name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var files = System.IO.Directory.EnumerateFiles(directory, "*.py", SearchOption.TopDirectoryOnly).ToList();

        string? Find(string fileName) =>
            files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));

        var entry = Find(name + ".py") ?? Find("main.py") ?? Find("__main__.py");
        if (entry is not null) return entry;

        var candidates = files.Where(f => !Path.GetFileName(f).StartsWith("__", StringComparison.Ordinal)).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    public static string? ResolveIcon(string directory) =>
        IconNames.Select(n => Path.Combine(directory, n)).FirstOrDefault(File.Exists);

    /// <summary>Icona di uno script singolo: file .png o .ico con lo stesso nome, accanto al .py.</summary>
    public static string? ResolveIconNamed(string directory, string stem) =>
        new[] { stem + ".png", stem + ".ico" }.Select(n => Path.Combine(directory, n)).FirstOrDefault(File.Exists);

    public static string ToDisplayName(string folderName) => folderName.Replace('_', ' ').Trim();
}
