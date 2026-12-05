using GeoDesktop.Core.Catalog;

namespace GeoDesktop.UI.Views;

/// <summary>
/// Astrazione del selettore di catalogo: ListView, ComboBox e voce di menu implementano la stessa interfaccia
/// e la finestra li mantiene sincronizzati. Un'implementazione espone un controllo da ospitare o una voce di menu.
/// </summary>
public interface IScriptSelectorView : IDisposable
{
    /// <summary>Controllo da inserire nel pannello centrale (null per il selettore a menu).</summary>
    Control? HostControl { get; }

    /// <summary>Voce da inserire nella barra dei menu (null per i selettori a controllo).</summary>
    ToolStripItem? MenuItem { get; }

    string? SelectedScriptId { get; set; }

    event EventHandler? SelectionChanged;

    /// <summary>Richiesta di avvio (doppio clic, Invio, clic su una voce di menu).</summary>
    event EventHandler? ScriptActivated;

    void SetScripts(IReadOnlyList<ScriptInfo> scripts);
    void SetEnabled(bool enabled);
}
