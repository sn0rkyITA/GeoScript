using System.Text.RegularExpressions;

namespace GeoDesktop.Core.Environment;

/// <summary>
/// Trasformazione pura del file <c>pythonXY._pth</c> del runtime Embeddable:
/// abilita <c>import site</c> e garantisce <c>Lib\site-packages</c> nel percorso di ricerca.
/// </summary>
public static partial class PthFilePatcher
{
    private const string SitePackagesLine = @"Lib\site-packages";
    private const string ImportSiteLine = "import site";

    [GeneratedRegex(@"^#\s*import\s+site\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex CommentedImportSite();

    public static IReadOnlyList<string> Patch(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var result = new List<string>();
        var siteEnabled = false;
        var hasSitePackages = false;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (CommentedImportSite().IsMatch(trimmed))
            {
                siteEnabled = true;
                result.Add(ImportSiteLine);
                continue;
            }
            if (trimmed == ImportSiteLine) siteEnabled = true;
            if (trimmed.Equals(SitePackagesLine, StringComparison.OrdinalIgnoreCase)) hasSitePackages = true;
            result.Add(line);
        }

        if (!siteEnabled) result.Add(ImportSiteLine);
        if (!hasSitePackages) result.Insert(result.FindIndex(l => l.Trim() == ImportSiteLine), SitePackagesLine);
        return result;
    }

    /// <summary>True se il file ha già <c>import site</c> attivo (non commentato).</summary>
    public static bool IsSiteEnabled(IEnumerable<string> lines) =>
        lines.Any(l => l.Trim() == ImportSiteLine);
}
