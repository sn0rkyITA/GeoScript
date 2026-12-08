namespace GeoDesktop.Core.Environment;

/// <summary>Esito della risoluzione import → distribuzione.</summary>
public enum MappingOutcome
{
    /// <summary>Risolto dal mapping esplicito (package_map.json o default).</summary>
    Mapped,
    /// <summary>Import coperto da una distribuzione già installata (packages_distributions).</summary>
    AlreadyInstalled,
    /// <summary>
    /// Nessun mapping esplicito, ma il nome è un identificatore PyPI valido e non protetto:
    /// si installa con quel nome e si verifica l'import dopo l'installazione.
    /// </summary>
    IdentityAssumed,
    /// <summary>Nessuna informazione e nome protetto/invalido: il resolver rifiuta di installare.</summary>
    NotMapped,
}

/// <summary>Modalità di provisioning.</summary>
public enum ProvisioningMode
{
    /// <summary>Solo analisi: nessuna installazione. Usato all'avvio per scaldare la cache.</summary>
    AnalyzeOnly,
    /// <summary>Analizza e installa il mancante, senza verifica post-install.</summary>
    Install,
    /// <summary>Analizza, installa e verifica che l'import provenga dalla distribuzione attesa.</summary>
    Full,
}

/// <summary>Una dipendenza richiesta, già risolta a livello di distribuzione.</summary>
public sealed record RequiredDependency(
    string ScriptId,
    string ImportModule,
    string? Distribution,
    string? RequiredVersion,
    string? InstalledVersion,
    MappingOutcome Outcome);

/// <summary>Una distribuzione assente o con versione insufficiente.</summary>
public sealed record MissingDependency(
    string Package,
    string? RequiredVersion,
    string? InstalledVersion)
{
    /// <summary>Spec per pip: "Pillow" oppure "Pillow>=10.0".</summary>
    public string ToRequirementSpec() =>
        string.IsNullOrWhiteSpace(RequiredVersion) ? Package : $"{Package}{RequiredVersion}";
}

/// <summary>Il modulo importato risolve a una distribuzione diversa da quella prevista.</summary>
public sealed record NamespaceConflict(
    string ImportModule,
    IReadOnlyList<string> Expected,
    IReadOnlyList<string> Actual,
    string? Origin);

/// <summary>Report dell'analisi: dipendenze risolte + import non risolti.</summary>
public sealed record DependencyReport(
    string ScriptId,
    IReadOnlyList<RequiredDependency> Required,
    IReadOnlyList<string> UnresolvedImports);

/// <summary>Esito del provisioning.</summary>
public sealed record ProvisioningResult(
    string ScriptId,
    IReadOnlyList<RequiredDependency> Required,
    IReadOnlyList<string> AlreadyPresent,
    IReadOnlyList<PackageInstallResult> Installed,
    IReadOnlyList<PackageInstallResult> Failed,
    IReadOnlyList<string> UnresolvedImports,
    IReadOnlyList<NamespaceConflict> Conflicts)
{
    /// <summary>True se tutte le dipendenze sono soddisfatte (nessun fallimento, nessun import irrisolto, nessun conflitto).</summary>
    public bool IsSatisfied =>
        Failed.Count == 0 && UnresolvedImports.Count == 0 && Conflicts.Count == 0;
}

/// <summary>Esito di una singola installazione pip (o del batch).</summary>
public sealed record PackageInstallResult(
    string Package,
    bool Succeeded,
    string? Error,
    string? RequiredVersion = null,
    string? InstalledVersion = null,
    IReadOnlyList<string>? TransitiveInstalled = null);