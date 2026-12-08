using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GeoDesktop.Core.Environment;

/// <summary>Voce di mapping: distribuzione PyPI e (opzionale) versione minima richiesta.</summary>
public sealed record DependencyMappingEntry(string Distribution, string? MinVersion = null);

/// <summary>Esito del lookup di un singolo import.</summary>
public sealed record MappingResult(
    string ImportName,
    MappingOutcome Outcome,
    string? Distribution,
    string? MinVersion);

/// <summary>
/// Mapping configurabile import → distribuzione. Accetta due formati in package_map.json:
///   "yaml": "PyYAML"
///   "cv2": { "distribution": "opencv-python", "minVersion": "4.8.0" }
/// </summary>
public sealed class DependencyMapping
{
    private static readonly IReadOnlyDictionary<string, DependencyMappingEntry> Defaults =
        new Dictionary<string, DependencyMappingEntry>(StringComparer.Ordinal)
        {
            ["cv2"] = new("opencv-python"),
            ["PIL"] = new("Pillow"),
            ["sklearn"] = new("scikit-learn"),
            ["skimage"] = new("scikit-image"),
            ["yaml"] = new("PyYAML"),
            ["bs4"] = new("beautifulsoup4"),
            ["dateutil"] = new("python-dateutil"),
            ["dotenv"] = new("python-dotenv"),
            ["serial"] = new("pyserial"),
            ["usb"] = new("pyusb"),
            ["zmq"] = new("pyzmq"),
            ["jwt"] = new("PyJWT"),
            ["git"] = new("GitPython"),
            ["magic"] = new("python-magic"),
            ["docx"] = new("python-docx"),
            ["pptx"] = new("python-pptx"),
            ["fitz"] = new("PyMuPDF"),
            ["attr"] = new("attrs"),
            ["Crypto"] = new("pycryptodome"),
            ["OpenGL"] = new("PyOpenGL"),
            ["OpenSSL"] = new("pyOpenSSL"),
            ["mpl_toolkits"] = new("matplotlib"),
            ["webview"] = new("pywebview"),
            ["win32api"] = new("pywin32"),
            ["win32con"] = new("pywin32"),
            ["win32com"] = new("pywin32"),
            ["win32gui"] = new("pywin32"),
            ["pythoncom"] = new("pywin32"),
            ["pywintypes"] = new("pywin32"),
        };

    /// <summary>
    /// Namespace il cui nome top-level esiste su PyPI come stub/namespace package e NON fornisce
    /// i sottomoduli attesi. Richiedono mapping esplicito in package_map.json.
    /// </summary>
    private static readonly HashSet<string> ProtectedNamespaces = new(StringComparer.Ordinal)
    {
        "google", "azure", "zope", "backports", "paste", "ruamel",
    };

    private readonly Dictionary<string, DependencyMappingEntry> _entries;

    /// <summary>Hash del file di mapping caricato: usato come componente della chiave di cache.</summary>
    public string VersionHash { get; }

    public DependencyMapping(
        IReadOnlyDictionary<string, DependencyMappingEntry>? overrides = null,
        string? sourceHash = null)
    {
        _entries = new Dictionary<string, DependencyMappingEntry>(Defaults, StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                if (!string.IsNullOrWhiteSpace(key) && value is not null)
                    _entries[key] = value;
            }
        }
        VersionHash = sourceHash ?? ComputeDefaultHash();
    }

    /// <summary>Carica package_map.json (se esiste), accettando i due formati.</summary>
    public static DependencyMapping FromFile(string path)
    {
        if (!File.Exists(path)) return new DependencyMapping();

        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DependencyMapping();
        }

        var hash = HashOf(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var overrides = new Dictionary<string, DependencyMappingEntry>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        overrides[property.Name] = new DependencyMappingEntry(
                            property.Value.GetString()!, null);
                        break;
                    case JsonValueKind.Object:
                        var dist = property.Value.TryGetProperty("distribution", out var d)
                            ? d.GetString() : null;
                        if (string.IsNullOrWhiteSpace(dist)) continue;
                        var min = property.Value.TryGetProperty("minVersion", out var v)
                            ? v.GetString() : null;
                        overrides[property.Name] = new DependencyMappingEntry(dist, min);
                        break;
                }
            }
            return new DependencyMapping(overrides, hash);
        }
        catch (JsonException)
        {
            return new DependencyMapping(sourceHash: hash);
        }
    }

    /// <summary>
    /// Risolve un import in quattro passi:
    /// mapping esplicito → distribuzione già installata → identità assunta → non mappato.
    /// L'identità non è mai assunta per i namespace protetti.
    /// </summary>
    public MappingResult Resolve(
        string importName,
        IReadOnlyDictionary<string, IReadOnlyList<string>> installedByImport)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importName);

        if (_entries.TryGetValue(importName, out var entry))
            return new MappingResult(importName, MappingOutcome.Mapped, entry.Distribution, entry.MinVersion);

        if (installedByImport.TryGetValue(importName, out var dists) && dists.Count > 0)
            return new MappingResult(importName, MappingOutcome.AlreadyInstalled, dists[0], null);

        if (ProtectedNamespaces.Contains(importName))
            return new MappingResult(importName, MappingOutcome.NotMapped, null, null);

        // Identità assunta solo se il nome è un identificatore PyPI valido.
        if (PackageNames.TryParse(importName, out _, out _))
            return new MappingResult(importName, MappingOutcome.IdentityAssumed, importName, null);

        return new MappingResult(importName, MappingOutcome.NotMapped, null, null);
    }

    private static string ComputeDefaultHash()
    {
        var builder = new StringBuilder();
        foreach (var (key, value) in Defaults.OrderBy(p => p.Key, StringComparer.Ordinal))
            builder.Append(key).Append('=').Append(value.Distribution).Append(';');
        return HashOf(builder.ToString());
    }

    private static string HashOf(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}