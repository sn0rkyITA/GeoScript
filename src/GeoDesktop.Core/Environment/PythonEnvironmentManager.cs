using System.IO.Compression;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Environment;

public sealed record BootstrapProgress(string Message, double? Fraction);

public sealed class RuntimeBootstrapException(
    string message,
    Exception? inner = null) : Exception(message, inner);

public sealed record PythonRuntimeOptions
{
    public string Version { get; init; } = "3.12.8";
    public Uri EmbedZipUrl => new($"https://www.python.org/ftp/python/{Version}/python-{Version}-embed-amd64.zip");
    public Uri GetPipUrl { get; init; } = new("https://bootstrap.pypa.io/get-pip.py");
}

public interface IPythonEnvironmentManager
{
    string PythonExecutablePath { get; }
    PythonSupportScripts SupportScripts { get; }

    /// <summary>Controllo rapido (solo file system): python.exe, <c>import site</c> attivo e modulo pip presenti.</summary>
    bool IsRuntimeReady();

    /// <summary>Costruisce il runtime se assente o incompleto (Auto-Bootstrap). Idempotente.</summary>
    Task EnsureRuntimeAsync(IProgress<BootstrapProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Elimina e ricostruisce il runtime.</summary>
    Task RepairRuntimeAsync(IProgress<BootstrapProgress>? progress, CancellationToken cancellationToken);
}

public sealed class PythonEnvironmentManager(
    AppPaths paths,
    IFileDownloader downloader,
    IProcessExecutor executor,
    IAppLogger logger,
    PythonRuntimeOptions? options = null) : IPythonEnvironmentManager
{
    private readonly AppPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IFileDownloader _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
    private readonly IProcessExecutor _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly PythonRuntimeOptions _options = options ?? new PythonRuntimeOptions();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string PythonExecutablePath => _paths.PythonExecutable;
    public PythonSupportScripts SupportScripts { get; } = new PythonSupportScripts(paths.SupportScriptsDirectory);

    public bool IsRuntimeReady() => IsRuntimeHealthy(_paths.RuntimeDirectory);

    public async Task EnsureRuntimeAsync(IProgress<BootstrapProgress>? progress, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureCoreAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RepairRuntimeAsync(IProgress<BootstrapProgress>? progress, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _logger.Info("Riparazione runtime: eliminazione dell'installazione esistente.");
            DeleteDirectory(_paths.RuntimeDirectory);
            await EnsureCoreAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureCoreAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct)
    {
        if (!IsRuntimeReady())
        {
            await BuildRuntimeAsync(progress, ct).ConfigureAwait(false);
        }
        SupportScripts.EnsureWritten();
    }

    private async Task BuildRuntimeAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct)
    {
        var staging = _paths.RuntimeStagingDirectory;
        var zipPath = Path.Combine(_paths.TempDirectory, $"python-{_options.Version}-embed-amd64.zip");
        var getPipPath = Path.Combine(_paths.TempDirectory, "get-pip.py");

        void Report(string message, double? fraction) => progress?.Report(new BootstrapProgress(message, fraction));

        try
        {
            _logger.Info($"Bootstrap runtime Python {_options.Version}.");
            DeleteDirectory(staging);
            Directory.CreateDirectory(_paths.TempDirectory);

            Report("Download di Python Embeddable…", 0);
            await _downloader.DownloadAsync(
                _options.EmbedZipUrl, zipPath,
                new InlineProgress<double>(f => Report("Download di Python Embeddable…", f * 0.5)), ct).ConfigureAwait(false);

            Report("Estrazione del runtime…", 0.5);
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true), ct).ConfigureAwait(false);
            File.Delete(zipPath);

            Report("Configurazione del runtime…", 0.6);
            PatchPthFiles(staging);

            Report("Download di pip…", 0.65);
            await _downloader.DownloadAsync(_options.GetPipUrl, getPipPath, null, ct).ConfigureAwait(false);

            Report("Installazione di pip…", 0.75);
            var result = await _executor.RunAsync(
                new ProcessSpec(
                    Path.Combine(staging, "python.exe"),
                    [getPipPath, "--no-warn-script-location", "--disable-pip-version-check"],
                    staging),
                ct).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new RuntimeBootstrapException($"Installazione di pip fallita (codice {result.ExitCode}): {result.StandardError.Trim()}");
            }
            File.Delete(getPipPath);

            // Rinomina atomica: il runtime compare in cartella definitiva solo se completo.
            DeleteDirectory(_paths.RuntimeDirectory);
            Directory.Move(staging, _paths.RuntimeDirectory);
            Report("Runtime pronto", 1);
            _logger.Info("Bootstrap runtime completato.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Error("Bootstrap runtime fallito.", ex);
            DeleteDirectory(staging);
            if (ex is RuntimeBootstrapException) throw;
            throw new RuntimeBootstrapException($"Impossibile preparare il runtime Python: {ex.Message}", ex);
        }
        catch (OperationCanceledException)
        {
            DeleteDirectory(staging);
            throw;
        }
        finally
        {
            TryDeleteFile(zipPath);
            TryDeleteFile(zipPath + ".part");
            TryDeleteFile(getPipPath);
            TryDeleteFile(getPipPath + ".part");
        }
    }

    private static void PatchPthFiles(string runtimeDirectory)
    {
        var pthFiles = Directory.GetFiles(runtimeDirectory, "*._pth");
        if (pthFiles.Length == 0)
        {
            throw new RuntimeBootstrapException("File ._pth non trovato nel pacchetto Python Embeddable.");
        }
        foreach (var pth in pthFiles)
        {
            File.WriteAllLines(pth, PthFilePatcher.Patch(File.ReadAllLines(pth)));
        }
    }

    private static bool IsRuntimeHealthy(string runtimeDirectory)
    {
        if (!File.Exists(Path.Combine(runtimeDirectory, "python.exe"))) return false;
        if (!File.Exists(Path.Combine(runtimeDirectory, "Lib", "site-packages", "pip", "__init__.py"))) return false;
        var pth = Directory.Exists(runtimeDirectory) ? Directory.GetFiles(runtimeDirectory, "*._pth").FirstOrDefault() : null;
        return pth is not null && PthFilePatcher.IsSiteEnabled(File.ReadAllLines(pth));
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>IProgress sincrono: nessun re-post sul SynchronizationContext, quindi nessun ordine invertito.</summary>
    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
