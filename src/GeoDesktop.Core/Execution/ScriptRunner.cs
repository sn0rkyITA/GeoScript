using System.Collections.Concurrent;
using System.Diagnostics;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Environment;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Execution;

public enum OutputStream { StandardOutput, StandardError }

public sealed class ScriptOutputEventArgs(
    Guid runId,
    string scriptId,
    OutputStream stream,
    string text) : EventArgs
{
    public Guid RunId { get; } = runId;
    public string ScriptId { get; } = scriptId;
    public OutputStream Stream { get; } = stream;
    public string Text { get; } = text;
}

public sealed record ScriptRunResult(Guid RunId, string ScriptId, int ExitCode, TimeSpan Duration, bool WasCancelled)
{
    public bool Succeeded => !WasCancelled && ExitCode == 0;
}

public interface IScriptRunner
{
    /// <summary>Sollevato dai thread di lettura dei processi: i sottoscrittori devono gestire il marshaling verso la UI.</summary>
    event EventHandler<ScriptOutputEventArgs>? OutputReceived;

    int RunningCount { get; }

    Task<ScriptRunResult> RunAsync(ScriptInfo script, IReadOnlyList<string>? arguments, CancellationToken cancellationToken);

    /// <summary>Termina tutti i processi figli in esecuzione (albero completo) e attende la loro chiusura.</summary>
    Task StopAllAsync();
}

/// <param name="runLog">Logger dedicato alle esecuzioni (output/errori degli script).</param>
public sealed class ScriptRunner(IPythonEnvironmentManager environment, IAppLogger runLog) : IScriptRunner
{
    private static readonly TimeSpan KillGracePeriod = TimeSpan.FromSeconds(5);

    private readonly IPythonEnvironmentManager _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly IAppLogger _runLog = runLog ?? throw new ArgumentNullException(nameof(runLog));
    private readonly ConcurrentDictionary<Guid, ActiveRun> _active = new();

    public event EventHandler<ScriptOutputEventArgs>? OutputReceived;

    public int RunningCount => _active.Count;

    public async Task<ScriptRunResult> RunAsync(ScriptInfo script, IReadOnlyList<string>? arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (!_environment.IsRuntimeReady())
        {
            throw new InvalidOperationException("Runtime Python non disponibile.");
        }
        _environment.SupportScripts.EnsureWritten();

        var runId = Guid.NewGuid();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var run = new ActiveRun(cts);
        _active[runId] = run;

        var commandLine = new List<string> { _environment.SupportScripts.LauncherPath, script.EntryPoint };
        if (arguments is not null) commandLine.AddRange(arguments);
        var spec = new ProcessSpec(_environment.PythonExecutablePath, commandLine, script.Directory);

        var stopwatch = Stopwatch.StartNew();
        var cancelled = false;
        var exitCode = -1;
        try
        {
            using var process = new Process { StartInfo = ProcessStartInfoFactory.Create(spec) };
            process.OutputDataReceived += (_, e) => Publish(runId, script.Id, OutputStream.StandardOutput, e.Data);
            process.ErrorDataReceived += (_, e) => Publish(runId, script.Id, OutputStream.StandardError, e.Data);

            _runLog.Info($"[{script.Id}] avvio ({runId:N})");
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                ProcessKiller.TryKillTree(process);
                using var grace = new CancellationTokenSource(KillGracePeriod);
                try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { _runLog.Warn($"[{script.Id}] il processo non si è chiuso entro il tempo previsto."); }
            }

            exitCode = process.HasExited ? process.ExitCode : -1;
        }
        finally
        {
            stopwatch.Stop();
            _active.TryRemove(runId, out _);
            run.Completed.TrySetResult();
        }

        var result = new ScriptRunResult(runId, script.Id, exitCode, stopwatch.Elapsed, cancelled);
        _runLog.Info($"[{script.Id}] terminato: codice {exitCode}, {(cancelled ? "interrotto, " : "")}{stopwatch.Elapsed.TotalSeconds:F1}s");
        return result;
    }

    public async Task StopAllAsync()
    {
        var runs = _active.Values.ToList();
        foreach (var run in runs) run.Cancel();
        await Task.WhenAll(runs.Select(r => r.Completed.Task)).ConfigureAwait(false);
    }

    private void Publish(Guid runId, string scriptId, OutputStream stream, string? data)
    {
        if (data is null) return;
        _runLog.Info($"[{scriptId}] {(stream == OutputStream.StandardError ? "err" : "out")}: {data}");
        try
        {
            OutputReceived?.Invoke(this, new ScriptOutputEventArgs(runId, scriptId, stream, data));
        }
        catch (Exception ex)
        {
            // Un sottoscrittore difettoso non deve far cadere il thread di lettura del processo.
            _runLog.Error("Eccezione in un gestore di OutputReceived.", ex);
        }
    }

    private sealed class ActiveRun(CancellationTokenSource cts)
    {
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Cancel()
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { /* esecuzione già conclusa */ }
        }
    }
}
