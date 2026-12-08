using System.Text.RegularExpressions;

namespace GeoDesktop.Core.Environment;

/// <summary>Normalizzazione dei nomi PyPI (PEP 503) e parsing minimale dei requisiti (PEP 508).</summary>
public static partial class PackageNames
{
    [GeneratedRegex(@"[-_.]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"^\s*(?<name>[A-Za-z0-9][A-Za-z0-9._\-]*)\s*(?<spec>[<>=!~].*)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex RequirementPattern();

    /// <summary>Parsing minimale: "Pillow>=10,<12" → ("pillow", ">=10,<12").</summary>
    public static bool TryParse(string requirement, out string name, out string? versionSpecifier)
    {
        name = string.Empty;
        versionSpecifier = null;
        if (string.IsNullOrWhiteSpace(requirement)) return false;
        var match = RequirementPattern().Match(requirement);
        if (!match.Success) return false;
        name = Separators().Replace(match.Groups["name"].Value, "-").ToLowerInvariant();
        if (match.Groups["spec"].Success)
            versionSpecifier = match.Groups["spec"].Value.Trim();
        return true;
    }

    /// <summary>Normalizza un nome/requisito; input non interpretabile → stringa vuota (da validare con TryParse).</summary>
    public static string Normalize(string requirement) =>
        TryParse(requirement, out var name, out _) ? name : string.Empty;

    /// <summary>True se la specifica (es. "&gt;=10", "==1.2.*") è soddisfatta dalla versione installata.</summary>
    public static bool VersionSatisfies(string installedVersion, string? versionSpecifier)
    {
        if (string.IsNullOrWhiteSpace(versionSpecifier)) return true;
        if (!Version.TryParse(installedVersion, out var installed)) return false;

        foreach (var raw in versionSpecifier.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryEvaluate(installed, raw)) return false;
        }
        return true;
    }

    private static bool TryEvaluate(Version installed, string clause)
    {
        if (clause.StartsWith(">=", StringComparison.Ordinal))
            return Version.TryParse(TrimWildcard(clause[2..]), out var v) && installed >= v;
        if (clause.StartsWith("<=", StringComparison.Ordinal))
            return Version.TryParse(TrimWildcard(clause[2..]), out var v) && installed <= v;
        if (clause.StartsWith("==", StringComparison.Ordinal))
            return Version.TryParse(TrimWildcard(clause[2..]), out var v) && installed == v;
        if (clause.StartsWith("!=", StringComparison.Ordinal))
            return Version.TryParse(TrimWildcard(clause[2..]), out var v) && installed != v;
        if (clause.StartsWith(">", StringComparison.Ordinal))
            return Version.TryParse(TrimWildcard(clause[1..]), out var v) && installed > v;
        if (clause.StartsWith("<", StringComparison.Ordinal))
            return Version.TryParse(TrimWildcard(clause[1..]), out var v) && installed < v;
        // Specificatori non riconosciuti (es. ~=): prudenzialmente non soddisfatto.
        return false;
    }

    private static string TrimWildcard(string value)
    {
        var trimmed = value.Trim();
        return trimmed.EndsWith(".*", StringComparison.Ordinal) ? trimmed[..^2] : trimmed;
    }
}