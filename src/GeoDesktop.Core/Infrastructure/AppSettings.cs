using System.Text.Json;

namespace GeoDesktop.Core.Infrastructure;

/// <summary>Impostazioni persistenti dell'utente (settings.json, accanto all'eseguibile).</summary>
public sealed record AppSettings
{
    /// <summary>Percorso assoluto della Cartella Utente con gli script aggiuntivi; null se non impostata.</summary>
    public string? UserFolder { get; init; }

    /// <summary>Percorso dell'editor per aprire gli script (notepad++.exe). Null: ricerca automatica, poi richiesta all'utente.</summary>
    public string? EditorPath { get; init; }
}

public interface ISettingsStore
{
    AppSettings Current { get; }

    /// <summary>Legge settings.json. File assente o corrotto: impostazioni predefinite (il corrotto viene conservato come .bad-*).</summary>
    void Load();

    /// <summary>Aggiorna e salva in modo atomico. Solleva IOException/UnauthorizedAccessException se il salvataggio fallisce (lo stato non cambia).</summary>
    void Save(AppSettings settings);
}

public sealed class SettingsStore(AppPaths paths, IAppLogger logger) : ISettingsStore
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
    private AppSettings _current = new();

    public AppSettings Current
    {
        get { lock (_gate) return _current; }
    }

    public void Load()
    {
        var loaded = ReadFromDisk();
        lock (_gate) _current = loaded;
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            var tmp = _paths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _paths.SettingsFile, overwrite: true);
            _current = settings;
        }
    }

    private AppSettings ReadFromDisk()
    {
        if (!File.Exists(_paths.SettingsFile)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_paths.SettingsFile), JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            var backup = $"{_paths.SettingsFile}.bad-{DateTime.Now:yyyyMMddHHmmss}";
            _logger.Error($"settings.json non leggibile, copia salvata in '{backup}'.", ex);
            try { File.Move(_paths.SettingsFile, backup, overwrite: true); }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException) { }
            return new AppSettings();
        }
    }
}
