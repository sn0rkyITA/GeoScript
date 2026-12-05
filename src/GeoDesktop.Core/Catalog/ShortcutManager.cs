using System.Text.Json;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Catalog;

public interface IShortcutManager
{
    IReadOnlyList<Shortcut> Shortcuts { get; }
    event EventHandler? Changed;

    void Load();
    Shortcut Add(ShortcutDraft draft);
    Shortcut Update(string id, ShortcutDraft draft);
    bool Remove(string id);

    /// <summary>Copia l'icona scelta in <c>icons\</c> (portabilità) e restituisce il percorso da salvare.</summary>
    string ImportIcon(string sourcePath);
}

public sealed class ShortcutManager(AppPaths paths, IAppLogger logger) : IShortcutManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly AppPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly object _gate = new();
    private List<Shortcut> _items = [];
    private IReadOnlyList<Shortcut> _snapshot = [];

    public event EventHandler? Changed;

    public IReadOnlyList<Shortcut> Shortcuts
    {
        get { lock (_gate) return _snapshot; }
    }

    public void Load()
    {
        lock (_gate)
        {
            _items = ReadFromDisk();
            _snapshot = _items.ToList();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Shortcut Add(ShortcutDraft draft)
    {
        var shortcut = BuildShortcut(Guid.NewGuid().ToString("N"), draft);
        lock (_gate)
        {
            _items.Add(shortcut);
            Commit();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return shortcut;
    }

    public Shortcut Update(string id, ShortcutDraft draft)
    {
        var updated = BuildShortcut(id, draft);
        string? previousIcon;
        lock (_gate)
        {
            var index = _items.FindIndex(s => s.Id == id);
            if (index < 0) throw new KeyNotFoundException($"Shortcut '{id}' non trovato.");
            previousIcon = _items[index].IconPath;
            _items[index] = updated;
            Commit();
            if (previousIcon != updated.IconPath) DeleteOwnedIconIfUnused(previousIcon);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var index = _items.FindIndex(s => s.Id == id);
            if (index < 0) return false;
            var removed = _items[index];
            _items.RemoveAt(index);
            Commit();
            DeleteOwnedIconIfUnused(removed.IconPath);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public string ImportIcon(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is not (".ico" or ".png"))
        {
            throw new ArgumentException("Formato icona non supportato (solo .ico o .png).", nameof(sourcePath));
        }
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Icona non trovata.", sourcePath);

        Directory.CreateDirectory(_paths.IconsDirectory);
        var destination = Path.Combine(_paths.IconsDirectory, Guid.NewGuid().ToString("N") + extension);
        File.Copy(sourcePath, destination);
        return _paths.MakeRelative(destination);
    }

    private static Shortcut BuildShortcut(string id, ShortcutDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var error = draft.Validate();
        if (error is not null) throw new ArgumentException(error, nameof(draft));
        var icon = string.IsNullOrWhiteSpace(draft.IconPath) ? null : draft.IconPath;
        return new Shortcut(id, draft.Name!.Trim(), draft.ScriptId!, icon);
    }

    private List<Shortcut> ReadFromDisk()
    {
        if (!File.Exists(_paths.ShortcutsFile)) return [];
        try
        {
            var file = JsonSerializer.Deserialize<ShortcutFile>(File.ReadAllText(_paths.ShortcutsFile), JsonOptions);
            return file?.Shortcuts?.Where(s => !string.IsNullOrWhiteSpace(s.Id)).ToList() ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // File corrotto: lo si conserva per ispezione e si riparte da vuoto invece di bloccare l'avvio.
            var backup = $"{_paths.ShortcutsFile}.bad-{DateTime.Now:yyyyMMddHHmmss}";
            _logger.Error($"user_shortcuts.json non leggibile, copia salvata in '{backup}'.", ex);
            try { File.Move(_paths.ShortcutsFile, backup, overwrite: true); }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException) { }
            return [];
        }
    }

    /// <summary>Da chiamare con il lock acquisito: persistenza atomica (tmp + rename) e nuovo snapshot.</summary>
    private void Commit()
    {
        var json = JsonSerializer.Serialize(new ShortcutFile { Version = 1, Shortcuts = _items }, JsonOptions);
        var tmp = _paths.ShortcutsFile + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _paths.ShortcutsFile, overwrite: true);
        _snapshot = _items.ToList();
    }

    private void DeleteOwnedIconIfUnused(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return;
        var full = _paths.ResolvePath(iconPath);
        var owned = _paths.IconsDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(owned, StringComparison.OrdinalIgnoreCase)) return;
        if (_items.Any(s => s.IconPath is not null && string.Equals(_paths.ResolvePath(s.IconPath), full, StringComparison.OrdinalIgnoreCase))) return;
        try { File.Delete(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn($"Icona non eliminata: {ex.Message}");
        }
    }

    private sealed class ShortcutFile
    {
        public int Version { get; set; } = 1;
        public List<Shortcut>? Shortcuts { get; set; }
    }
}
