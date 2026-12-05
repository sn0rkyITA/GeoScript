using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Environment;

public sealed record ProvisioningResult(
    string ScriptId,
    IReadOnlyList<string> Required,
    IReadOnlyList<string> Installed,
    IReadOnlyList<PackageInstallResult> Failed)
{
    /// <summary>True se tutte le dipendenze sono presenti (già in cache o installate ora).</summary>
    public bool IsSatisfied => Failed.Count == 0;
}

public interface IDependencyProvisioner
{
    /// <summary>Analizza lo script e installa in anticipo i pacchetti mancanti. Con rete assente non solleva: restituisce i fallimenti.</summary>
    Task<ProvisioningResult> ProvisionAsync(ScriptInfo script, IProgress<string>? progress, CancellationToken cancellationToken);
}

public sealed class DependencyProvisioner(
    IDependencyAnalyzer analyzer,
    IPackageManager packages,
    IAppLogger logger) : IDependencyProvisioner
{
    private readonly IDependencyAnalyzer _analyzer = analyzer ?? throw new ArgumentNullException(nameof(analyzer));
    private readonly IPackageManager _packages = packages ?? throw new ArgumentNullException(nameof(packages));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public async Task<ProvisioningResult> ProvisionAsync(ScriptInfo script, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        var report = await _analyzer.AnalyzeAsync(script, cancellationToken).ConfigureAwait(false);
        var missing = await _packages.GetMissingAsync(report.RequiredPackages, cancellationToken).ConfigureAwait(false);
        if (missing.Count == 0) return new ProvisioningResult(script.Id, report.RequiredPackages, [], []);

        _logger.Info($"'{script.Id}': pacchetti mancanti: {string.Join(", ", missing)}");
        var results = await _packages.InstallAsync(missing, progress, cancellationToken).ConfigureAwait(false);
        return new ProvisioningResult(
            script.Id,
            report.RequiredPackages,
            results.Where(r => r.Succeeded).Select(r => r.Package).ToList(),
            results.Where(r => !r.Succeeded).ToList());
    }
}
