using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace GeoDesktop.Core.Infrastructure;

public sealed record ProcessSpec(string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory = null);

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Astrae l'esecuzione di processi "a risultato" (pip, analisi AST) per renderla testabile.</summary>
public interface IProcessExecutor
{
    Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancellationToken);
}

internal static class ProcessStartInfoFactory
{
    /// <summary>Processo senza finestra, senza shell, con I/O UTF-8 e ambiente Python isolato.</summary>
    public static ProcessStartInfo Create(ProcessSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var psi = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (spec.WorkingDirectory is not null) psi.WorkingDirectory = spec.WorkingDirectory;
        foreach (var arg in spec.Arguments) psi.ArgumentList.Add(arg);

        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        psi.Environment.Remove("PYTHONHOME");
        psi.Environment.Remove("PYTHONPATH");
        return psi;
    }
}

internal static class ProcessKiller
{
    public static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Già terminato o non terminabile: nulla da fare.
        }
    }
}

public sealed class ProcessExecutor : IProcessExecutor
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();

        using var process = new Process { StartInfo = ProcessStartInfoFactory.Create(spec) };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProcessKiller.TryKillTree(process);
            try { await Task.WhenAll(stdout, stderr).WaitAsync(DrainTimeout).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException) { }
            throw;
        }

        return new ProcessResult(
            process.ExitCode,
            await stdout.ConfigureAwait(false),
            await stderr.ConfigureAwait(false));
    }
}
