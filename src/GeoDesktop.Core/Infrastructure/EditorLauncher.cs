using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace GeoDesktop.Core.Infrastructure;

/// <summary>Apre un file in un editor esterno (Notepad++) e ne individua l'eseguibile.</summary>
public interface IEditorLauncher
{
    /// <summary>Cerca notepad++.exe nelle posizioni standard e nel registro. Restituisce null se non trovato.</summary>
    string? FindDefaultEditor();

    /// <summary>Avvia l'editor sul file senza attenderne la chiusura. Solleva Win32Exception/InvalidOperationException se l'avvio fallisce.</summary>
    void Open(string editorPath, string filePath);
}

public sealed class NotepadPlusPlusLauncher : IEditorLauncher
{
    private const string ExecutableName = "notepad++.exe";

    public string? FindDefaultEditor()
    {
        foreach (var candidate in StandardLocations())
        {
            if (File.Exists(candidate)) return candidate;
        }
        return FindInRegistry();
    }

    public void Open(string editorPath, string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(editorPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        // Nessun -multiInst: se Notepad++ è già aperto il file si apre in una nuova scheda.
        var startInfo = new ProcessStartInfo(editorPath) { UseShellExecute = false };
        startInfo.ArgumentList.Add(filePath);
        using var process = Process.Start(startInfo);
    }

    private static IEnumerable<string> StandardLocations()
    {
        var folders = new[]
        {
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            yield return Path.Combine(folder, "Notepad++", ExecutableName);
        }
    }

    /// <summary>Sola lettura del registro (nessuna scrittura): chiave "App Paths" registrata dall'installer.</summary>
    private static string? FindInRegistry()
    {
        if (!OperatingSystem.IsWindows()) return null;

        const string appPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + ExecutableName;
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(appPathsKey);
                    if (key?.GetValue(null) is string path && File.Exists(path)) return path;
                }
                catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                {
                    // Chiave non leggibile: si prova la successiva.
                }
            }
        }
        return null;
    }
}
