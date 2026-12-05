using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Environment;

public sealed record DependencyReport(
    string ScriptId,
    IReadOnlyList<string> ExternalImports,
    IReadOnlyList<string> RequiredPackages);

public interface IDependencyAnalyzer
{
    Task<DependencyReport> AnalyzeAsync(ScriptInfo script, CancellationToken cancellationToken);
}

/// <summary>
/// Deduce le dipendenze leggendo i sorgenti .py con il modulo <c>ast</c> del Python embedded:
/// gli script non vengono modificati e non servono requirements.txt.
/// </summary>
public sealed class DependencyAnalyzerService(
    IPythonEnvironmentManager environment,
    IProcessExecutor executor,
    PackageNameMapper mapper,
    IAppLogger logger) : IDependencyAnalyzer
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "__pycache__", ".git", ".venv", "venv", "env", "node_modules",
    };

    private readonly IPythonEnvironmentManager _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly IProcessExecutor _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    private readonly PackageNameMapper _mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly ConcurrentDictionary<string, (string Stamp, DependencyReport Report)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<DependencyReport> AnalyzeAsync(ScriptInfo script, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (!_environment.IsRuntimeReady())
        {
            throw new InvalidOperationException("Runtime Python non disponibile: impossibile analizzare le dipendenze.");
        }
        _environment.SupportScripts.EnsureWritten();

        var files = (script.IsSingleFile ? EnumerateSingleScriptFiles(script) : EnumeratePythonFiles(script.Directory)).ToList();
        var local = script.IsSingleFile ? CollectSiblingModuleNames(script.Directory) : CollectLocalModuleNames(script.Directory);

        // I nomi locali entrano nel timbro: aggiungere un file affiancato che lo script importa cambia il risultato.
        var stamp = ComputeStamp(files) + "||" + string.Join(',', local.Order(StringComparer.Ordinal));
        if (_cache.TryGetValue(script.Id, out var cached) && cached.Stamp == stamp) return cached.Report;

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

        var stdlib = new HashSet<string>(output.Stdlib, StringComparer.Ordinal);
        var external = output.Imports
            .Where(name => !stdlib.Contains(name) && !local.Contains(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var packages = external
            .Select(_mapper.Map)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _logger.Info($"Dipendenze di '{script.Id}': {(packages.Count == 0 ? "(nessuna)" : string.Join(", ", packages))}");
        return new DependencyReport(script.Id, external, packages);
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

    /// <summary>
    /// Script singolo (sezione speciale): solo l'entry-point più i moduli di supporto '_*.py' della stessa cartella.
    /// Gli altri .py affiancati sono script indipendenti e NON vengono analizzati (i loro pacchetti non vanno installati).
    /// </summary>
    private static IEnumerable<string> EnumerateSingleScriptFiles(ScriptInfo script)
    {
        yield return script.EntryPoint;
        foreach (var file in Directory.EnumerateFiles(script.Directory, "_*.py"))
        {
            if (string.Equals(Path.GetExtension(file), ".py", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(file, script.EntryPoint, StringComparison.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }
    }

    /// <summary>Nomi locali di uno script singolo: ogni .py e ogni sottocartella al primo livello (non sono pacchetti PyPI).</summary>
    private static HashSet<string> CollectSiblingModuleNames(string directory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.py"))
        {
            names.Add(Path.GetFileNameWithoutExtension(file));
        }
        foreach (var dir in Directory.EnumerateDirectories(directory)) names.Add(Path.GetFileName(dir));
        return names;
    }

    /// <summary>Nomi di moduli/pacchetti locali: file .py e cartelle presenti nella cartella dello script.</summary>
    private static HashSet<string> CollectLocalModuleNames(string root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in EnumeratePythonFiles(root)) names.Add(Path.GetFileNameWithoutExtension(file));
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            names.Add(Path.GetFileName(dir));
        }
        return names;
    }

    private static string ComputeStamp(IEnumerable<string> files) =>
        string.Join('|', files.Order(StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var info = new FileInfo(f);
            return $"{f}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }));

    private sealed class AstOutput
    {
        [JsonPropertyName("imports")] public List<string> Imports { get; set; } = [];
        [JsonPropertyName("stdlib")] public List<string> Stdlib { get; set; } = [];
        [JsonPropertyName("errors")] public List<AstError> Errors { get; set; } = [];
    }

    private sealed class AstError
    {
        [JsonPropertyName("file")] public string File { get; set; } = "";
        [JsonPropertyName("message")] public string Message { get; set; } = "";
    }
}
