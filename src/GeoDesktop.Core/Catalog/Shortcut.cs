namespace GeoDesktop.Core.Catalog;

/// <summary>Pulsante "Avvio Veloce" persistito in user_shortcuts.json.</summary>
public sealed record Shortcut(string Id, string Name, string ScriptId, string? IconPath);

/// <summary>Dati inseriti dall'utente nella finestra di configurazione di un pulsante.</summary>
public sealed record ShortcutDraft(string? Name, string? ScriptId, string? IconPath)
{
    public const int MaxNameLength = 40;

    /// <summary>Restituisce il messaggio di errore, oppure null se i dati sono validi.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) return "Il nome del pulsante è obbligatorio.";
        if (Name.Trim().Length > MaxNameLength) return $"Il nome può avere al massimo {MaxNameLength} caratteri.";
        if (string.IsNullOrWhiteSpace(ScriptId)) return "Seleziona uno script dal catalogo.";
        return null;
    }
}
