using System.Text.Json;

namespace GeoDesktop.Core.Environment;

using GeoDesktop.Core.Infrastructure;

public interface IPackageManager
{
    /// <summary>Incrementa ad ogni installazione riuscita: usato per invalidare la cache delle distribuzioni.</summary>
    int InstallGeneration { get; }

    /// <summary>Restituisce le dipendenze assenti o con versione insufficiente.</summary>
    Task<IReadOnlyList<MissingDependency>> GetMissingAsync(
        IReadOnlyList<RequiredDependency> required, CancellationToken cancellationToken);

    /// <summary>Installa in un unico batch (le transitive sono risolte da pip).</summary>
    Task<IReadOnlyList<PackageInstallResult>> InstallAsync(
        IReadOnlyList<MissingDependency> missing, IProgress<string>? progress, CancellationToken cancellationToken);

    /// <summary>Verifica che ogni import risolva alla distribuzione attesa (richiede importlib).</summary>
    Task<IReadOnlyList<NamespaceConflict>> VerifyImportsAsync(
        IReadOnlyList<RequiredDependency> required, CancellationToken cancellationToken);
}

public sealed class PipPackageManager(
    IPythonEnvironmentManager environment,
    IProcessExecutor executor,
    IAppLogger logger) : IPackageManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IPythonEnvironmentManager _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly IProcessExecutor _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly SemaphoreSlim _pipGate = new(1, 1);
    private int _installGeneration;
    private bool _sanityChecked;

    public int InstallGeneration => Volatile.Read(ref _installGeneration);

    public async Task<IReadOnlyList<MissingDependency>> GetMissingAsync(
        IReadOnlyList<RequiredDependency> required, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(required);
        if (required.Count == 0) return [];

        await _pipGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSanityAsync(cancellationToken).ConfigureAwait(false);
            var installed = await GetInstalledVersionsAsync(cancellationToken).ConfigureAwait(false);

            var result = new List<MissingDependency>();
            foreach (var dependency in required)
            {
                if (dependency.Distribution is null) continue;
                if (dependency.Outcome == MappingOutcome.NotMapped) continue;

                var name = PackageNames.Normalize(dependency.Distribution);
                if (string.IsNullOrEmpty(name))
                {
                    _logger.Warn($"Distribuzione non valida ignorata: '{dependency.Distribution}'.");
                    continue;
                }

                installed.TryGetValue(name, out var installedVersion);
                if (installedVersion is not null &&
                    PackageNames.VersionSatisfies(installedVersion, dependency.RequiredVersion))
                {
                    continue;
                }

                result.Add(new MissingDependency(
                    dependency.Distribution,
                    dependency.RequiredVersion,
                    installedVersion));
            }
            return result;
        }
        finally
        {
            _pipGate.Release();
        }
    }

    public async Task<IReadOnlyList<PackageInstallResult>> InstallAsync(
        IReadOnlyList<MissingDependency> missing, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(missing);
        if (missing.Count == 0) return [];

        await _pipGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSanityAsync(cancellationToken).ConfigureAwait(false);

            var specs = missing
                .Select(m => m.ToRequirementSpec())
                .Where(s => !string.IsNullOrWhiteSpace(s) && !s.StartsWith('-'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (specs.Count == 0) return [];

            progress?.Report($"Installazione di {specs.Count} pacchetti…");
            foreach (var spec in specs) _logger.Info($"[dep] pip install {spec}");

            var arguments = new List<string>
            {
                "-m", "pip", "install",
                "--disable-pip-version-check",
                "--no-input",
                "--no-warn-script-location",
                "--report", "-",
            };
            arguments.AddRange(specs);

            var result = await _executor.RunAsync(
                new ProcessSpec(_environment.PythonExecutablePath, arguments), cancellationToken).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                var error = LastNonEmptyLine(result.StandardError) ?? $"pip ha restituito {result.ExitCode}.";
                _logger.Warn($"[dep] pip install fallito: {error}");
                return specs.Select(s => new PackageInstallResult(s, false, error)).ToList();
            }

            var report = ParseReport(result.StandardOutput);
            var installedNames = report.Distributions
                .Select(d => d.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList();

            Interlocked.Increment(ref _installGeneration);

            var check = await RunPipCheckAsync(cancellationToken).ConfigureAwait(false);
            if (!check.Succeeded)
            {
                _logger.Warn($"[dep] pip check segnala incoerenze: {check.StandardError.Trim()}");
            }

            return specs.Select(spec =>
            {
                var norm = PackageNames.Normalize(spec);
                var installedVersion = report.Distributions
                    .FirstOrDefault(d => string.Equals(PackageNames.Normalize(d.Name), norm, StringComparison.OrdinalIgnoreCase))?.Version;
                var transitive = report.Distributions
                    .Select(d => d.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n) && !string.Equals(PackageNames.Normalize(n), norm, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                _logger.Info($"[dep] azione=install package={spec} installed={installedVersion ?? "?"} transitive={string.Join(",", transitive)}");
                return new PackageInstallResult(spec, true, null, null, installedVersion, transitive);
            }).ToList();
        }
        finally
        {
            _pipGate.Release();
        }
    }

    public async Task<IReadOnlyList<NamespaceConflict>> VerifyImportsAsync(
        IReadOnlyList<RequiredDependency> required, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(required);
        var conflicts = new List<NamespaceConflict>();

        foreach (var dependency in required)
        {
            if (dependency.Distribution is null || dependency.Outcome == MappingOutcome.NotMapped) continue;
            cancellationToken.ThrowIfCancellationRequested();

            var expected = new[] { dependency.Distribution };
            var result = await _executor.RunAsync(
                new ProcessSpec(
                    _environment.PythonExecutablePath,
                    [_environment.SupportScripts.VerifyImportsPath, dependency.ImportModule, string.Join(",", expected)]),
                cancellationToken).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                _logger.Warn($"[dep] verify fallita per '{dependency.ImportModule}': {result.StandardError.Trim()}");
                conflicts.Add(new NamespaceConflict(dependency.ImportModule, expected, [], null));
                continue;
            }

            var verification = JsonSerializer.Deserialize<VerifyOutput>(result.StandardOutput, JsonOptions);
            if (verification is null || !verification.Ok)
            {
                _logger.Warn(
                    $"[dep] conflitto namespace: import={dependency.ImportModule} expected={string.Join(",", expected)} " +
                    $"actual={string.Join(",", verification?.Distributions ?? [])} origin={verification?.Origin}");
                conflicts.Add(new NamespaceConflict(
                    dependency.ImportModule,
                    expected,
                    verification?.Distributions ?? [],
                    verification?.Origin));
            }
            else
            {
                _logger.Info($"[dep] verify ok: import={dependency.ImportModule} dist={dependency.Distribution} origin={verification.Origin}");
            }
        }

        return conflicts;
    }

    private async Task EnsureSanityAsync(CancellationToken ct)
    {
        if (_sanityChecked) return;
        _environment.SupportScripts.EnsureWritten();

        var result = await _executor.RunAsync(
            new ProcessSpec(_environment.PythonExecutablePath, [_environment.SupportScripts.RuntimeInfoPath]), ct)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Verifica runtime fallita: {result.StandardError.Trim()}");
        }

        var info = JsonSerializer.Deserialize<RuntimeInfoOutput>(result.StandardOutput, JsonOptions)
                   ?? throw new InvalidOperationException("Output di verifica runtime non valido.");

        var runtimeDirectory = Path.GetFullPath(Path.GetDirectoryName(_environment.PythonExecutablePath)!);
        if (string.IsNullOrWhiteSpace(info.Purelib) ||
            !Path.GetFullPath(info.Purelib).StartsWith(runtimeDirectory, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Il runtime embedded non è isolato: purelib='{info.Purelib}' non è sotto '{runtimeDirectory}'. " +
                $"Verificare PYTHONHOME/PYTHONPATH e il file _pth.");
        }

        _sanityChecked = true;
    }

    private async Task<Dictionary<string, string>> GetInstalledVersionsAsync(CancellationToken ct)
    {
        _environment.SupportScripts.EnsureWritten();
        var result = await _executor.RunAsync(
            new ProcessSpec(_environment.PythonExecutablePath, [_environment.SupportScripts.InstalledPackagesPath]), ct)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Impossibile elencare i pacchetti installati: {result.StandardError.Trim()}");
        }
        var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(result.StandardOutput)
                  ?? throw new InvalidOperationException("Elenco pacchetti non valido.");
        return raw.ToDictionary(
            p => PackageNames.Normalize(p.Key),
            p => p.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    private async Task<ProcessResult> RunPipCheckAsync(CancellationToken ct) =>
        await _executor.RunAsync(
            new ProcessSpec(_environment.PythonExecutablePath, ["-m", "pip", "check", "--disable-pip-version-check"]),
            ct).ConfigureAwait(false);

    private static PipReport ParseReport(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var distributions = new List<PipReportEntry>();
            if (document.RootElement.TryGetProperty("install", out var install))
            {
                foreach (var item in install.EnumerateArray())
                {
                    var metadata = item.GetProperty("metadata");
                    var name = metadata.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var version = metadata.TryGetProperty("version", out var v) ? v.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name))
                        distributions.Add(new PipReportEntry(name!, version));
                }
            }
            return new PipReport(distributions);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new PipReport([]);
        }
    }

    private static string? LastNonEmptyLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

    private sealed record PipReport(IReadOnlyList<PipReportEntry> Distributions);
    private sealed record PipReportEntry(string Name, string? Version);

    private sealed class VerifyOutput
    {
        public bool Ok { get; set; }
        public List<string> Distributions { get; set; } = [];
        public List<string> Expected { get; set; } = [];
        public string? Origin { get; set; }
        public string? Error { get; set; }
    }

    private sealed class RuntimeInfoOutput
    {
        public string Prefix { get; set; } = "";
        public string Executable { get; set; } = "";
        public string Purelib { get; set; } = "";
        public string Platlib { get; set; } = "";
        public string Stdlib { get; set; } = "";
    }
}