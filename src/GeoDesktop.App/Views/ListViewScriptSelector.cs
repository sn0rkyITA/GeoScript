using GeoDesktop.Core.Catalog;
using GeoDesktop.UI.Controls;

namespace GeoDesktop.UI.Views;

public sealed class ListViewScriptSelector : IScriptSelectorView
{
    private const int IconSize = 24;
    private const string CatalogGroupHeader = "Catalogo";
    private const string UserFolderGroupHeader = "Cartella Utente";
    private const string UtilityGroupHeader = "Cartella Utente › Utility";
    private static readonly Color UserFolderColor = Color.SeaGreen;

    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.None,
        BorderStyle = BorderStyle.FixedSingle,
        ShowItemToolTips = true,
    };
    private readonly ListViewGroup _catalogGroup = new(CatalogGroupHeader, HorizontalAlignment.Left);
    private readonly ListViewGroup _userFolderGroup = new(UserFolderGroupHeader, HorizontalAlignment.Left);
    private readonly ListViewGroup _utilityGroup = new(UtilityGroupHeader, HorizontalAlignment.Left);

    // ImageList.Images.Add conserva un RIFERIMENTO all'immagine e la copia nativa avviene solo quando la
    // lista crea il proprio handle (all'assegnazione a SmallImageList): le bitmap vanno quindi tenute vive
    // finché vive la lista e distrutte insieme a lei, mai subito dopo Add.
    private readonly ContextMenuStrip _contextMenu = new();
    private readonly ToolStripMenuItem _openInEditorItem = new("Apri con Notepad++");
    private string? _contextScriptId;

    private IReadOnlyList<ScriptInfo> _scripts = [];
    private IReadOnlyDictionary<string, string?> _shortcutIconsByScriptId = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    private ImageList? _images;
    private readonly List<Image> _ownedImages = [];
    private bool _updating;

    public ListViewScriptSelector()
    {
        _list.Columns.Add("Script", -2);
        _list.SizeChanged += (_, _) => _list.Columns[0].Width = Math.Max(120, _list.ClientSize.Width - 4);
        _list.SelectedIndexChanged += (_, _) => { if (!_updating) SelectionChanged?.Invoke(this, EventArgs.Empty); };
        _list.ItemActivate += (_, _) => ScriptActivated?.Invoke(this, EventArgs.Empty);

        _contextMenu.Items.Add(_openInEditorItem);
        _contextMenu.Opening += OnContextMenuOpening;
        _openInEditorItem.Click += (_, _) =>
        {
            if (_contextScriptId is not null) OpenInEditorRequested?.Invoke(this, _contextScriptId);
        };
        _list.ContextMenuStrip = _contextMenu;
    }

    public Control? HostControl => _list;
    public ToolStripItem? MenuItem => null;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ScriptActivated;

    /// <summary>Voce "Apri con Notepad++" del menu contestuale (specifica di questo selettore, non dell'interfaccia comune).</summary>
    public event EventHandler<string>? OpenInEditorRequested;

    public string? SelectedScriptId
    {
        get => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as string : null;
        set
        {
            foreach (ListViewItem item in _list.Items)
            {
                var match = value is not null && string.Equals(item.Tag as string, value, StringComparison.OrdinalIgnoreCase);
                if (item.Selected != match) item.Selected = match;
            }
        }
    }

    public void SetScripts(IReadOnlyList<ScriptInfo> scripts)
    {
        _scripts = scripts;
        RebuildList();
    }

    public void SetShortcutIcons(IReadOnlyDictionary<string, string?> iconPathsByScriptId)
    {
        _shortcutIconsByScriptId = iconPathsByScriptId;
        RebuildList();
    }

    private void RebuildList()
    {
        var previous = SelectedScriptId;
        _updating = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();

            var oldImages = _images;
            var oldOwned = _ownedImages.ToList();
            _ownedImages.Clear();

            var images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(IconSize, IconSize) };
            _images = images;
            _list.SmallImageList = images; // da qui la lista ha creato l'handle e le immagini sono copiate

            oldImages?.Dispose();
            foreach (var image in oldOwned) image.Dispose();

            // Le intestazioni di gruppo compaiono solo quando c'è almeno uno script della Cartella Utente
            // (i gruppi senza elementi non vengono mostrati da ListView).
            _list.Groups.Clear();
            _list.Groups.AddRange([_catalogGroup, _userFolderGroup, _utilityGroup]);
            _list.ShowGroups = _scripts.Any(s => s.Origin == ScriptOrigin.UserFolder);

            foreach (var script in _scripts)
            {
                var icon = ResolveScriptIcon(script);
                AddImage(images, script.Id, icon);

                var isUser = script.Origin == ScriptOrigin.UserFolder;
                var item = new ListViewItem(script.DisplayName)
                {
                    Tag = script.Id,
                    ImageKey = script.Id,
                    Group = script.Section is not null ? _utilityGroup : isUser ? _userFolderGroup : _catalogGroup,
                    ToolTipText = script.IsSingleFile ? script.EntryPoint : isUser ? $"{script.Directory}  ({UserFolderGroupHeader})" : script.Directory,
                };
                if (isUser) item.ForeColor = UserFolderColor;
                _list.Items.Add(item);
            }
            SelectedScriptId = previous;
        }
        finally
        {
            _list.EndUpdate();
            _updating = false;
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private Image ResolveScriptIcon(ScriptInfo script)
    {
        // 1. Icona già presente nella cartella/file dello script
        var folderIcon = IconLoader.TryLoad(script.IconPath, IconSize);
        if (folderIcon is not null) return folderIcon;

        // 2. Icona scelta per questo script in Avvio Veloce
        if (_shortcutIconsByScriptId.TryGetValue(script.Id, out var quickLaunchIconPath) &&
            !string.IsNullOrWhiteSpace(quickLaunchIconPath))
        {
            var qlIcon = IconLoader.TryLoad(quickLaunchIconPath, IconSize);
            if (qlIcon is not null) return qlIcon;
        }

        // 3. Fallback con iniziali colorate come in QuickLaunchPanel
        return IconLoader.CreateInitialIcon(script.DisplayName, IconSize);
    }

    public void SetEnabled(bool enabled) => _list.Enabled = enabled;

    private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var point = _list.PointToClient(Cursor.Position);
        var item = _list.GetItemAt(point.X, point.Y);
        if (item is null && !_list.ClientRectangle.Contains(point) && _list.SelectedItems.Count > 0)
        {
            item = _list.SelectedItems[0];
        }

        if (item?.Tag is not string id)
        {
            e.Cancel = true;
            return;
        }
        _contextScriptId = id;
        if (!item.Selected) item.Selected = true;
    }

    public void Dispose()
    {
        _list.Dispose();
        _contextMenu.Dispose();
        _images?.Dispose();
        foreach (var image in _ownedImages) image.Dispose();
        _ownedImages.Clear();
    }

    private void AddImage(ImageList target, string key, Image image)
    {
        _ownedImages.Add(image);
        target.Images.Add(key, image);
    }
}