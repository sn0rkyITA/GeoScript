using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Environment;

public interface IDependencyAnalyzer
{
    Task<DependencyReport> AnalyzeAsync(ScriptInfo script, CancellationToken cancellationToken);
}

/// <summary>
/// Deduce le dipendenze leggendo i sorgenti .py con il modulo <c>ast</c> del Python embedded e
/// risolvendo import → distribuzione tramite mapping esplicito + metadata del runtime.
/// </summary>
public sealed class DependencyAnalyzerService(
    IPythonEnvironmentManager environment,
    IProcessExecutor executor,
    IPackageManager packages,
    DependencyMapping mapping,
    IAppLogger logger) : IDependencyAnalyzer
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "__pycache__", ".git", ".venv", "venv", "env", "node_modules",
    };

    private readonly IPythonEnvironmentManager _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly IProcessExecutor _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    private readonly IPackageManager _packages = packages ?? throw new ArgumentNullException(nameof(packages));
    private readonly DependencyMapping _mapping = mapping ?? throw new ArgumentNullException(nameof(mapping));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly ConcurrentDictionary<string, (string Stamp, DependencyReport Report)> _cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _distributionsGate = new();
    private int _distributionsGeneration = -1;
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _distributions =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public async Task<DependencyReport> AnalyzeAsync(ScriptInfo script, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (!_environment.IsRuntimeReady())
        {
            throw new InvalidOperationException("Runtime Python non disponibile: impossibile analizzare le dipendenze.");
        }
        _environment.SupportScripts.EnsureWritten();

        var files = (script.IsSingleFile
                ? EnumerateSingleScriptFiles(script)
                : EnumeratePythonFiles(script.Directory))
            .ToList();
        var local = script.IsSingleFile
            ? CollectSiblingModuleNames(script.Directory)
            : CollectLocalModuleNames(script.Directory);

        var stamp = ComputeStamp(files)
                    + "||locals:" + ComputeLocalContentStamp(script, local)
                    + "||map:" + _mapping.VersionHash
                    + "||runtime:" + RuntimeFingerprint()
                    + "||inst:" + _packages.InstallGeneration;

        if (_cache.TryGetValue(script.Id, out var cached) && cached.Stamp == stamp)
            return cached.Report;

        var report = files.Count == 0
            ? new DependencyReport(script.Id, [], [])
            : await AnalyzeFilesAsync(script, files, local, cancellationToken).ConfigureAwait(false);

        _cache[script.Id] = (stamp, report);
        return report;
    }

    private async Task<DependencyReport> AnalyzeFilesAsync(
        ScriptInfo script, List<string> files, HashSet<string> local, CancellationToken ct)
    {
        var arguments = new List<string> { _environment.SupportScripts.AstImportsPath };
        arguments.AddRange(files);
        var result = await _executor.RunAsync(
            new ProcessSpec(_environment.PythonExecutablePath, arguments, script.Directory), ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Analisi AST fallita per '{script.Id}': {result.StandardError.Trim()}");
        }

        var output = JsonSerializer.Deserialize<AstOutput>(result.StandardOutput, JsonOptions)
                     ?? throw new InvalidOperationException("Output dell'analisi AST non valido.");
        foreach (var error in output.Errors)
        {
            _logger.Warn($"Analisi AST: {error.File}: {error.Message}");
        }

        var external = output.External
            .Where(name => !local.Contains(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var distributions = await GetDistributionsAsync(ct).ConfigureAwait(false);
        var required = new List<RequiredDependency>();
        var unresolved = new List<string>();

        foreach (var importName in external)
        {
            var resolution = _mapping.Resolve(importName, distributions);
            switch (resolution.Outcome)
            {
                case MappingOutcome.Mapped:
                    _logger.Info(
                        $"[dep] script={script.Id} import={importName} dist={resolution.Distribution} " +
                        $"req={resolution.MinVersion ?? "*"} outcome=mapped");
                    required.Add(new RequiredDependency(
                        script.Id, importName, resolution.Distribution, resolution.MinVersion, null, resolution.Outcome));
                    break;

                case MappingOutcome.AlreadyInstalled:
                    _logger.Info(
                        $"[dep] script={script.Id} import={importName} dist={resolution.Distribution} outcome=already-installed");
                    required.Add(new RequiredDependency(
                        script.Id, importName, resolution.Distribution, null, null, resolution.Outcome));
                    break;

                case MappingOutcome.IdentityAssumed:
                    _logger.Info(
                        $"[dep] script={script.Id} import={importName} dist={resolution.Distribution} outcome=identity-assumed " +
                        "(nome import = nome distribuzione; verifica post-install obbligatoria)");
                    required.Add(new RequiredDependency(
                        script.Id, importName, resolution.Distribution, null, null, resolution.Outcome));
                    break;

                default:
                    _logger.Warn(
                        $"[dep] script={script.Id} import={importName} outcome=unmapped " +
                        "(namespace protetto o nome non valido: aggiungere a package_map.json)");
                    unresolved.Add(importName);
                    break;
            }
        }

        _logger.Info(
            $"[dep] script={script.Id} externals={external.Count} resolved={required.Count} unresolved={unresolved.Count}");
        return new DependencyReport(script.Id, required, unresolved);
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetDistributionsAsync(CancellationToken ct)
    {
        var currentGeneration = _packages.InstallGeneration;
        lock (_distributionsGate)
        {
            if (_distributionsGeneration == currentGeneration) return _distributions;
        }

        _environment.SupportScripts.EnsureWritten();
        var result = await _executor.RunAsync(
            new ProcessSpec(_environment.PythonExecutablePath, [_environment.SupportScripts.DistributionsPath]),
            ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            _logger.Warn($"Impossibile leggere packages_distributions(): {result.StandardError.Trim()}");
            return _distributions;
        }

        var raw = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(result.StandardOutput, JsonOptions)
                  ?? [];
        var map = raw.ToDictionary(
            p => p.Key,
            p => (IReadOnlyList<string>)p.Value,
            StringComparer.Ordinal);
        lock (_distributionsGate)
        {
            _distributions = map;
            _distributionsGeneration = currentGeneration;
        }
        return map;
    }

    private string RuntimeFingerprint()
    {
        var exe = _environment.PythonExecutablePath;
        if (!File.Exists(exe)) return "missing";
        var info = new FileInfo(exe);
        return $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    private static string ComputeStamp(IEnumerable<string> files) =>
        string.Join('|', files.Order(StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var info = new FileInfo(f);
            return $"{f}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }));

    private static string ComputeLocalContentStamp(ScriptInfo script, HashSet<string> local)
    {
        // Include il contenuto (non solo i nomi) dei moduli locali: se un file locale aggiunge un import,
        // la cache va invalidata anche se il nome del modulo non cambia.
        var builder = new StringBuilder();
        foreach (var name in local.Order(StringComparer.Ordinal))
        {
            builder.Append(name).Append(';');
        }
        if (Directory.Exists(script.Directory))
        {
            foreach (var file in Directory.EnumerateFiles(script.Directory, "*.py", SearchOption.TopDirectoryOnly)
                         .Order(StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(file);
                builder.Append(file).Append(':').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks).Append(';');
            }
        }
        return builder.ToString();
    }

    private static IEnumerable<string> EnumeratePythonFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(directory, "*.py")) yield return file;
            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                if (!SkippedDirectories.Contains(Path.GetFileName(sub))) pending.Push(sub);
            }
        }
    }

    private static IEnumerable<string> EnumerateSingleScriptFiles(ScriptInfo script)
    {
        yield return script.EntryPoint;
        foreach (var file in Directory.EnumerateFiles(script.Directory, "_*.py"))
        {
            if (!string.Equals(file, script.EntryPoint, StringComparison.OrdinalIgnoreCase))
                yield return file;
        }
    }

    private static HashSet<string> CollectSiblingModuleNames(string directory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.py"))
            names.Add(Path.GetFileNameWithoutExtension(file));
        foreach (var dir in Directory.EnumerateDirectories(directory))
            names.Add(Path.GetFileName(dir));
        return names;
    }

    private static HashSet<string> CollectLocalModuleNames(string root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in EnumeratePythonFiles(root))
            names.Add(Path.GetFileNameWithoutExtension(file));
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            names.Add(Path.GetFileName(dir));
        return names;
    }

    private sealed class AstOutput
    {
        [JsonPropertyName("imports")] public List<string> Imports { get; set; } = [];
        [JsonPropertyName("external")] public List<string> External { get; set; } = [];
        [JsonPropertyName("stdlib")] public List<string> Stdlib { get; set; } = [];
        [JsonPropertyName("errors")] public List<AstError> Errors { get; set; } = [];
    }

    private sealed class AstError
    {
        [JsonPropertyName("file")] public string File { get; set; } = "";
        [JsonPropertyName("message")] public string Message { get; set; } = "";
    }
}