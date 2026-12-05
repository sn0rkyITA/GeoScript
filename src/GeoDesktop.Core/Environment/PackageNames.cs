using System.Text.Json;
using System.Text.RegularExpressions;

namespace GeoDesktop.Core.Environment;

/// <summary>Normalizzazione dei nomi PyPI (PEP 503) e rimozione di specificatori di versione.</summary>
public static partial class PackageNames
{
    [GeneratedRegex(@"[-_.]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"^\s*([A-Za-z0-9][A-Za-z0-9._\-]*)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingName();

    /// <summary>"Pillow>=10" → "pillow"; "opencv_python" → "opencv-python".</summary>
    public static string Normalize(string requirement)
    {
        var match = LeadingName().Match(requirement);
        var name = match.Success ? match.Groups[1].Value : requirement.Trim();
        return Separators().Replace(name, "-").ToLowerInvariant();
    }
}

/// <summary>Mappa il nome di import Python sul nome del pacchetto PyPI quando differiscono.</summary>
public sealed class PackageNameMapper
{
    private static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["cv2"] = "opencv-python",
        ["PIL"] = "Pillow",
        ["sklearn"] = "scikit-learn",
        ["skimage"] = "scikit-image",
        ["yaml"] = "PyYAML",
        ["bs4"] = "beautifulsoup4",
        ["dateutil"] = "python-dateutil",
        ["dotenv"] = "python-dotenv",
        ["serial"] = "pyserial",
        ["usb"] = "pyusb",
        ["zmq"] = "pyzmq",
        ["jwt"] = "PyJWT",
        ["git"] = "GitPython",
        ["magic"] = "python-magic",
        ["docx"] = "python-docx",
        ["pptx"] = "python-pptx",
        ["fitz"] = "PyMuPDF",
        ["attr"] = "attrs",
        ["Crypto"] = "pycryptodome",
        ["OpenGL"] = "PyOpenGL",
        ["mpl_toolkits"] = "matplotlib",
        ["win32api"] = "pywin32",
        ["win32con"] = "pywin32",
        ["win32com"] = "pywin32",
        ["win32gui"] = "pywin32",
        ["pythoncom"] = "pywin32",
        ["pywintypes"] = "pywin32",
    };

    private readonly Dictionary<string, string> _map;

    public PackageNameMapper(IEnumerable<KeyValuePair<string, string>>? overrides = null)
    {
        _map = new Dictionary<string, string>(Defaults, StringComparer.Ordinal);
        if (overrides is null) return;
        foreach (var (key, value) in overrides)
        {
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value)) _map[key] = value;
        }
    }

    /// <summary>Crea il mapper includendo le eventuali sostituzioni utente da <c>package_map.json</c> ({"import":"pacchetto"}).</summary>
    public static PackageNameMapper FromFile(string path)
    {
        if (!File.Exists(path)) return new PackageNameMapper();
        try
        {
            var overrides = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            return new PackageNameMapper(overrides);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new PackageNameMapper();
        }
    }

    public string Map(string importName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importName);
        return _map.TryGetValue(importName, out var package) ? package : importName;
    }
}
