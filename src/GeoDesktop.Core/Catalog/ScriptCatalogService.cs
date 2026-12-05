using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Catalog;

public interface IScriptCatalogService : IDisposable
{
    /// <summary>Script del catalogo predefinito seguiti da quelli della Cartella Utente (ciascun gruppo ordinato per nome).</summary>
    IReadOnlyList<ScriptInfo> Scripts { get; }

    /// <summary>Percorso della Cartella Utente impostata (anche se al momento non raggiungibile), altrimenti null.</summary>
    string? UserFolder { get; }

    /// <summary>True se una Cartella Utente è impostata ed esiste (es. false con USB scollegata o rete assente).</summary>
    bool IsUserFolderAvailable { get; }

    /// <summary>Sollevato (anche da thread in background) quando cambia il contenuto di una delle cartelle monitorate.</summary>
    event EventHandler? CatalogChanged;

    /// <summary>Esegue la prima scansione e avvia il monitoraggio delle modifiche.</summary>
    void Start();

    void Refresh();

    /// <summary>Imposta (o con null/vuoto rimuove) la Cartella Utente e riscansiona. Non valida il percorso: vedi <see cref="UserFolderRules"/>.</summary>
    void SetUserFolder(string? path);

    bool TryGet(string scriptId, out ScriptInfo script);
}

/// <summary>Regole di validità per la scelta della Cartella Utente.</summary>
public static class UserFolderRules
{
    /// <summary>Restituisce il messaggio di errore, oppure null se la cartella è utilizzabile.</summary>
    public static string? Validate(AppPaths paths, string? candidate)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(candidate)) return "Nessuna cartella selezionata.";

        string full;
        try { full = Path.GetFullPath(candidate); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Percorso non valido.";
        }
        if (!Directory.Exists(full)) return "La cartella selezionata non esiste.";

        var scripts = Path.GetFullPath(paths.ScriptsDirectory);
        if (SamePath(full, scripts)) return "La Cartella Utente non può coincidere con la cartella 'scripts' del catalogo predefinito.";
        if (IsInside(full, scripts)) return "La Cartella Utente non può trovarsi dentro la cartella 'scripts' del catalogo predefinito.";
        if (IsInside(scripts, full)) return "La Cartella Utente non può contenere la cartella 'scripts' del catalogo predefinito.";
        return null;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                      b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                      StringComparison.OrdinalIgnoreCase);

    /// <summary>True se <paramref name="child"/> è un discendente (stretto) di <paramref name="parent"/>.</summary>
    private static bool IsInside(string child, string parent)
    {
        var prefix = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return child.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class ScriptCatalogService(AppPaths paths, IAppLogger logger) : IScriptCatalogService
{
    private static readonly TimeSpan DebounceInterval = TimeSpan.FromMilliseconds(500);
    private static readonly HashSet<string> WatchedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".py", ".png", ".ico" };

    private readonly AppPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly object _gate = new();
    private IReadOnlyList<ScriptInfo> _scripts = [];
    private string? _userFolder;
    private FileSystemWatcher? _defaultWatcher;
    private FileSystemWatcher? _userWatcher;
    private Timer? _debounce;
    private bool _started;
    private bool _disposed;
    private bool _missingLogged;

    public event EventHandler? CatalogChanged;

    public IReadOnlyList<ScriptInfo> Scripts
    {
        get { lock (_gate) return _scripts; }
    }

    public string? UserFolder
    {
        get { lock (_gate) return _userFolder; }
    }

    public bool IsUserFolderAvailable
    {
        get
        {
            var folder = UserFolder;
            return folder is not null && Directory.Exists(folder);
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
            Directory.CreateDirectory(_paths.ScriptsDirectory);
            _debounce = new Timer(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
            _defaultWatcher = CreateWatcher(_paths.ScriptsDirectory);
            SyncUserWatcherLocked();
        }
        Refresh();
    }

    public void SetUserFolder(string? path)
    {
        var normalized = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        bool started;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (string.Equals(_userFolder, normalized, StringComparison.OrdinalIgnoreCase)) return;
            _userFolder = normalized;
            _missingLogged = false;
            DisposeUserWatcherLocked();
            started = _started;
            if (started) SyncUserWatcherLocked();
        }
        _logger.Info(normalized is null ? "Cartella Utente rimossa." : $"Cartella Utente impostata: '{normalized}'.");
        if (started) Refresh();
    }

    public void Refresh()
    {
        string? userFolder;
        lock (_gate)
        {
            if (_disposed) return;
            userFolder = _userFolder;
            if (_started) SyncUserWatcherLocked(); // riaggancia il monitoraggio se la cartella è tornata disponibile
        }

        var scanned = new List<ScriptInfo>(ScanRoot(_paths.ScriptsDirectory, ScriptOrigin.Catalog));
        if (userFolder is not null)
        {
            if (Directory.Exists(userFolder))
            {
                lock (_gate) _missingLogged = false;
                scanned.AddRange(ScanRoot(userFolder, ScriptOrigin.UserFolder));
                scanned.AddRange(ScanUtility(userFolder));
            }
            else
            {
                bool firstTime;
                lock (_gate)
                {
                    firstTime = !_missingLogged;
                    _missingLogged = true;
                }
                if (firstTime) _logger.Warn($"Cartella Utente non raggiungibile: '{userFolder}'.");
            }
        }

        lock (_gate)
        {
            if (_disposed) return;
            _scripts = scanned;
        }
        _logger.Info($"Catalogo aggiornato: {scanned.Count} script.");
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool TryGet(string scriptId, out ScriptInfo script)
    {
        var found = Scripts.FirstOrDefault(s => string.Equals(s.Id, scriptId, StringComparison.OrdinalIgnoreCase));
        script = found!;
        return found is not null;
    }

    private List<ScriptInfo> ScanRoot(string root, ScriptOrigin origin)
    {
        var result = new List<ScriptInfo>();
        if (!Directory.Exists(root)) return result;

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var folderName = Path.GetFileName(directory);
                if (folderName.StartsWith('.') || folderName.StartsWith('_')) continue;
                // La sezione speciale non è mai uno script "a cartella": ha una scansione propria (ScanUtility).
                if (origin == ScriptOrigin.UserFolder &&
                    string.Equals(folderName, ScriptFolderConventions.UtilitySectionName, StringComparison.OrdinalIgnoreCase)) continue;
                var id = origin == ScriptOrigin.UserFolder ? ScriptFolderConventions.UserFolderIdPrefix + folderName : folderName;
                try
                {
                    var entry = ScriptFolderConventions.ResolveEntryPoint(directory);
                    if (entry is null)
                    {
                        _logger.Warn($"Cartella '{folderName}' ignorata: entry-point assente o ambiguo.");
                        continue;
                    }
                    result.Add(new ScriptInfo(
                        id, ScriptFolderConventions.ToDisplayName(folderName), directory, entry,
                        ScriptFolderConventions.ResolveIcon(directory), origin));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.Warn($"Cartella '{folderName}' non leggibile: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn($"Cartella '{root}' non leggibile: {ex.Message}");
        }
        return [.. result.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Sezione speciale: ogni .py al primo livello è uno script a sé; i file che iniziano con '_' sono moduli di supporto.</summary>
    private List<ScriptInfo> ScanUtility(string userRoot)
    {
        var result = new List<ScriptInfo>();
        var folder = Path.Combine(userRoot, ScriptFolderConventions.UtilitySectionName);
        if (!Directory.Exists(folder)) return result;

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (!string.Equals(Path.GetExtension(file), ".py", StringComparison.OrdinalIgnoreCase)) continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                if (stem.StartsWith('_') || stem.StartsWith('.')) continue;

                result.Add(new ScriptInfo(
                    $"{ScriptFolderConventions.UserFolderIdPrefix}{ScriptFolderConventions.UtilitySectionName}/{stem}",
                    ScriptFolderConventions.ToDisplayName(stem),
                    folder,
                    file,
                    ScriptFolderConventions.ResolveIconNamed(folder, stem),
                    ScriptOrigin.UserFolder,
                    ScriptFolderConventions.UtilitySectionName));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn($"Sezione '{ScriptFolderConventions.UtilitySectionName}' non leggibile: {ex.Message}");
        }
        return [.. result.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }

    // ---- monitoraggio (chiamare i metodi *Locked con _gate acquisito) ----

    private FileSystemWatcher? CreateWatcher(string root)
    {
        try
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            };
            watcher.Created += OnFileSystemEvent;
            watcher.Deleted += OnFileSystemEvent;
            watcher.Changed += OnFileSystemEvent;
            watcher.Renamed += OnFileSystemEvent;
            watcher.Error += (_, e) => _logger.Warn($"FileSystemWatcher '{root}': {e.GetException().Message}");
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException)
        {
            // Tipico di percorsi di rete o volumi rimossi: si resta sull'aggiornamento manuale.
            _logger.Warn($"Monitoraggio non attivo per '{root}': {ex.Message}");
            return null;
        }
    }

    private void SyncUserWatcherLocked()
    {
        var folder = _userFolder;
        if (folder is null || !Directory.Exists(folder))
        {
            DisposeUserWatcherLocked();
            return;
        }
        _userWatcher ??= CreateWatcher(folder);
    }

    private void DisposeUserWatcherLocked()
    {
        _userWatcher?.Dispose();
        _userWatcher = null;
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        if (e.FullPath.Contains("__pycache__", StringComparison.OrdinalIgnoreCase)) return;
        var extension = Path.GetExtension(e.FullPath);
        if (extension.Length > 0 && !WatchedExtensions.Contains(extension)) return;
        lock (_gate)
        {
            if (!_disposed) _debounce?.Change(DebounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _defaultWatcher?.Dispose();
            _userWatcher?.Dispose();
            _debounce?.Dispose();
            _defaultWatcher = null;
            _userWatcher = null;
            _debounce = null;
        }
    }
}
