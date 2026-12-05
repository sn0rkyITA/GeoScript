using GeoDesktop.Core.Catalog;

namespace GeoDesktop.UI.Views;

/// <summary>
/// Selettore a menu: il clic su una voce seleziona e avvia lo script. Gli script della Cartella Utente seguono il
/// catalogo, ciascun gruppo con la propria intestazione.
/// </summary>
public sealed class MenuScriptSelector : IScriptSelectorView
{
    private const string UserFolderHeader = "Cartella Utente";
    private const string UtilityHeader = "Cartella Utente › Utility";
    private static readonly Color UserFolderColor = Color.SeaGreen;

    private readonly ToolStripMenuItem _root = new("&Catalogo");
    private string? _selectedId;

    public MenuScriptSelector() => ShowEmpty();

    public Control? HostControl => null;
    public ToolStripItem? MenuItem => _root;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ScriptActivated;

    public string? SelectedScriptId
    {
        get => _selectedId;
        set
        {
            _selectedId = value;
            foreach (var item in _root.DropDownItems.OfType<ToolStripMenuItem>())
            {
                item.Checked = value is not null && string.Equals(item.Tag as string, value, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public void SetScripts(IReadOnlyList<ScriptInfo> scripts)
    {
        var previous = _selectedId;
        DisposeItems();
        if (scripts.Count == 0)
        {
            ShowEmpty();
        }
        else
        {
            var catalog = scripts.Where(s => s.Origin == ScriptOrigin.Catalog).ToList();
            var user = scripts.Where(s => s.Origin == ScriptOrigin.UserFolder && s.Section is null).ToList();
            var utility = scripts.Where(s => s.Origin == ScriptOrigin.UserFolder && s.Section is not null).ToList();

            foreach (var script in catalog) _root.DropDownItems.Add(CreateItem(script, userFolder: false));
            AddSection(UserFolderHeader, user, hasPrevious: catalog.Count > 0);
            AddSection(UtilityHeader, utility, hasPrevious: catalog.Count + user.Count > 0);
        }
        SelectedScriptId = previous;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetEnabled(bool enabled) => _root.Enabled = enabled;

    public void Dispose()
    {
        DisposeItems();
        _root.Dispose();
    }

    private void AddSection(string header, List<ScriptInfo> scripts, bool hasPrevious)
    {
        if (scripts.Count == 0) return;
        if (hasPrevious) _root.DropDownItems.Add(new ToolStripSeparator());
        _root.DropDownItems.Add(new ToolStripMenuItem(header) { Enabled = false });
        foreach (var script in scripts) _root.DropDownItems.Add(CreateItem(script, userFolder: true));
    }

    private ToolStripMenuItem CreateItem(ScriptInfo script, bool userFolder)
    {
        var item = new ToolStripMenuItem(script.DisplayName)
        {
            Tag = script.Id,
            ToolTipText = script.IsSingleFile ? script.EntryPoint : script.Directory,
        };
        if (userFolder) item.ForeColor = UserFolderColor;
        item.Click += (_, _) =>
        {
            SelectedScriptId = script.Id;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            ScriptActivated?.Invoke(this, EventArgs.Empty);
        };
        return item;
    }

    private void ShowEmpty() => _root.DropDownItems.Add(new ToolStripMenuItem("(nessuno script)") { Enabled = false });

    private void DisposeItems()
    {
        foreach (var item in _root.DropDownItems.Cast<ToolStripItem>().ToList())
        {
            _root.DropDownItems.Remove(item);
            item.Dispose();
        }
    }
}
