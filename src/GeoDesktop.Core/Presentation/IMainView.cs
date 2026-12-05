using System.ComponentModel;
using GeoDesktop.Core.Catalog;

namespace GeoDesktop.Core.Presentation;

public enum ConsoleLineKind { Output, Error, Info }

/// <summary>Elemento del pannello Avvio Veloce già pronto per il rendering.</summary>
public sealed record QuickLaunchItem(Shortcut Shortcut, string? IconFullPath, bool IsAvailable);

/// <summary>
/// Passive View della finestra principale: solo rendering ed eventi, nessuna logica.
/// Tutti i metodi possono essere invocati da qualsiasi thread: l'implementazione esegue il marshaling sul thread UI.
/// </summary>
public interface IMainView
{
    event EventHandler? ViewLoaded;
    event EventHandler? RunRequested;
    event EventHandler? StopRequested;
    event EventHandler? RefreshCatalogRequested;
    event EventHandler? RepairRuntimeRequested;
    event EventHandler? OpenScriptsFolderRequested;
    event EventHandler? ChooseUserFolderRequested;
    event EventHandler? ClearUserFolderRequested;

    /// <summary>Richiesta di aprire lo script (Id) nell'editor esterno.</summary>
    event EventHandler<string>? OpenInEditorRequested;
    event EventHandler? AddShortcutRequested;
    event EventHandler<string>? ShortcutInvoked;
    event EventHandler<string>? ShortcutEditRequested;
    event EventHandler<string>? ShortcutRemoveRequested;
    event EventHandler<CancelEventArgs>? ClosingRequested;

    /// <summary>Percorsi (file .py o cartelle) trascinati sul form. Il presenter decide la politica.</summary>
    event EventHandler<IReadOnlyList<string>>? ScriptsDropped;

    /// <summary>Script attualmente selezionato nel selettore di catalogo (null se nessuno).</summary>
    string? SelectedScriptId { get; }

    void SetScripts(IReadOnlyList<ScriptInfo> scripts);
    void SetShortcuts(IReadOnlyList<QuickLaunchItem> items);
    void AppendConsole(string text, ConsoleLineKind kind);
    void SetStatus(string text);

    /// <param name="fraction">0..1 per una percentuale, null per nascondere la barra.</param>
    void SetProgress(double? fraction);

    /// <summary>Blocca/sblocca i controlli di esecuzione (es. durante il bootstrap).</summary>
    void SetBusy(bool busy);

    void SetRunning(bool anyScriptRunning);
    void ShowError(string message);
    void ShowInfo(string message);
    bool Confirm(string message);

    /// <summary>Mostra la finestra modale; restituisce null se l'utente annulla.</summary>
    ShortcutDraft? ShowShortcutDialog(IReadOnlyList<ScriptInfo> scripts, ShortcutDraft? initial);

    void OpenFolder(string path);

    /// <summary>Finestra di scelta cartella; restituisce il percorso scelto oppure null se l'utente annulla.</summary>
    string? ShowFolderDialog(string? initialPath);

    /// <summary>Finestra di scelta del file eseguibile dell'editor; null se l'utente annulla.</summary>
    string? ShowEditorDialog();

    /// <summary>Aggiorna lo stato della Cartella Utente (null = non impostata; isAvailable = raggiungibile).</summary>
    void SetUserFolderInfo(string? path, bool isAvailable);

    /// <summary>Esegue l'azione sul thread UI.</summary>
    void Post(Action action);

    void CloseView();
}