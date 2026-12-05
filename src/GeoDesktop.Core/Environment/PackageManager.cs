using System.Text.Json;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Environment;

public sealed record PackageInstallResult(string Package, bool Succeeded, string? Error);

public interface IPackageManager
{
    /// <summary>Restituisce, tra quelli richiesti, i pacchetti non ancora presenti in site-packages.</summary>
    Task<IReadOnlyList<string>> GetMissingAsync(IEnumerable<string> packages, CancellationToken cancellationToken);

    /// <summary>Installa i pacchetti uno per volta: il fallimento di uno (es. rete assente) non blocca gli altri.</summary>
    Task<IReadOnlyList<PackageInstallResult>> InstallAsync(
        IEnumerable<string> packages, IProgress<string>? progress, CancellationToken cancellationToken);
}

public sealed class PipPackageManager(
    IPythonEnvironmentManager environment,
    IProcessExecutor executor,
    IAppLogger logger) : IPackageManager
{
    private readonly IPythonEnvironmentManager _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly IProcessExecutor _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly SemaphoreSlim _pipGate = new(1, 1);

    public async Task<IReadOnlyList<string>> GetMissingAsync(IEnumerable<string> packages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var required = packages.ToList();
        if (required.Count == 0) return [];

        await _pipGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var installed = await GetInstalledAsync(cancellationToken).ConfigureAwait(false);
            return required.Where(p => !installed.Contains(PackageNames.Normalize(p))).ToList();
        }
        finally
        {
            _pipGate.Release();
        }
    }

    public async Task<IReadOnlyList<PackageInstallResult>> InstallAsync(
        IEnumerable<string> packages, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var results = new List<PackageInstallResult>();

        await _pipGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var package in packages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await InstallOneAsync(package, progress, cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            _pipGate.Release();
        }
        return results;
    }

    private async Task<PackageInstallResult> InstallOneAsync(string package, IProgress<string>? progress, CancellationToken ct)
    {
        // Un nome che inizia con '-' verrebbe interpretato da pip come opzione.
        if (string.IsNullOrWhiteSpace(package) || package.StartsWith('-'))
        {
            return new PackageInstallResult(package, false, "Nome pacchetto non valido.");
        }

        progress?.Report($"Installazione di {package}…");
        _logger.Info($"pip install {package}");
        var result = await _executor.RunAsync(
            new ProcessSpec(
                _environment.PythonExecutablePath,
                ["-m", "pip", "install", "--disable-pip-version-check", "--no-warn-script-location", package]),
            ct).ConfigureAwait(false);

        if (result.Succeeded) return new PackageInstallResult(package, true, null);

        var error = LastNonEmptyLine(result.StandardError) ?? $"pip ha restituito il codice {result.ExitCode}.";
        _logger.Warn($"pip install {package} fallito: {error}");
        return new PackageInstallResult(package, false, error);
    }

    private async Task<HashSet<string>> GetInstalledAsync(CancellationToken ct)
    {
        _environment.SupportScripts.EnsureWritten();
        var result = await _executor.RunAsync(
            new ProcessSpec(_environment.PythonExecutablePath, [_environment.SupportScripts.InstalledPackagesPath]), ct)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Impossibile elencare i pacchetti installati: {result.StandardError.Trim()}");
        }

        var names = JsonSerializer.Deserialize<List<string>>(result.StandardOutput)
                    ?? throw new InvalidOperationException("Elenco pacchetti non valido.");
        return names.Select(PackageNames.Normalize).ToHashSet(StringComparer.Ordinal);
    }

    private static string? LastNonEmptyLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
}
