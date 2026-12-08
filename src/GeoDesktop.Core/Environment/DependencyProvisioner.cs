using System.Collections.Concurrent;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Environment;

public interface IDependencyProvisioner
{
    Task<ProvisioningResult> ProvisionAsync(
        ScriptInfo script,
        ProvisioningMode mode,
        IProgress<string>? progress,
        CancellationToken cancellationToken);
}

public sealed class DependencyProvisioner(
    IDependencyAnalyzer analyzer,
    IPackageManager packages,
    IAppLogger logger) : IDependencyProvisioner
{
    private readonly IDependencyAnalyzer _analyzer = analyzer ?? throw new ArgumentNullException(nameof(analyzer));
    private readonly IPackageManager _packages = packages ?? throw new ArgumentNullException(nameof(packages));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    // scriptId -> InstallGeneration al momento dell'ultima verifica riuscita.
    private readonly ConcurrentDictionary<string, int> _verifiedGeneration = new(StringComparer.OrdinalIgnoreCase);

    public async Task<ProvisioningResult> ProvisionAsync(
        ScriptInfo script, ProvisioningMode mode, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);

        var report = await _analyzer.AnalyzeAsync(script, cancellationToken).ConfigureAwait(false);

        if (mode == ProvisioningMode.AnalyzeOnly)
        {
            return new ProvisioningResult(
                script.Id, report.Required, [], [], [], report.UnresolvedImports, []);
        }

        var missing = await _packages.GetMissingAsync(report.Required, cancellationToken).ConfigureAwait(false);

        var alreadyPresent = report.Required
            .Where(r => r.Distribution is not null &&
                        !missing.Any(m => string.Equals(
                            PackageNames.Normalize(m.Package),
                            PackageNames.Normalize(r.Distribution),
                            StringComparison.OrdinalIgnoreCase)))
            .Select(r => r.Distribution!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        IReadOnlyList<PackageInstallResult> installResults = [];
        if (missing.Count > 0)
        {
            _logger.Info(
                $"[dep] script={script.Id} missing={string.Join(", ", missing.Select(m => m.ToRequirementSpec()))}");
            installResults = await _packages
                .InstallAsync(missing, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        // La verifica ha senso solo se TUTTO è andato a buon fine:
        // niente install fallite e niente import irrisolti. Altrimenti aggiunge solo rumore.
        IReadOnlyList<NamespaceConflict> conflicts = [];
        var allInstallsOk = installResults.All(r => r.Succeeded);
        if (mode == ProvisioningMode.Full
            && allInstallsOk
            && report.UnresolvedImports.Count == 0
            && ShouldVerify(script.Id))
        {
            conflicts = await _packages
                .VerifyImportsAsync(report.Required, cancellationToken)
                .ConfigureAwait(false);

            if (conflicts.Count == 0)
            {
                _verifiedGeneration[script.Id] = _packages.InstallGeneration;
            }
        }

        var result = new ProvisioningResult(
            script.Id,
            report.Required,
            alreadyPresent,
            installResults.Where(r => r.Succeeded).ToList(),
            installResults.Where(r => !r.Succeeded).ToList(),
            report.UnresolvedImports,
            conflicts);

        _logger.Info(
            $"[dep] script={script.Id} required={result.Required.Count} already={result.AlreadyPresent.Count} " +
            $"installed={result.Installed.Count} failed={result.Failed.Count} " +
            $"unresolved={result.UnresolvedImports.Count} conflicts={result.Conflicts.Count} satisfied={result.IsSatisfied}");

        return result;
    }

    private bool ShouldVerify(string scriptId)
    {
        if (!_verifiedGeneration.TryGetValue(scriptId, out var generation)) return true;
        return generation != _packages.InstallGeneration;
    }
}