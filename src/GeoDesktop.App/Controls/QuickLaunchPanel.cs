using GeoDesktop.Core.Presentation;

namespace GeoDesktop.UI.Controls;

/// <summary>Pannello "Avvio Veloce": pulsanti personalizzati (nome + icona) con menu contestuale Modifica/Rimuovi.</summary>
public sealed class QuickLaunchPanel : UserControl
{
    private const int ButtonWidth = 104;
    private const int ButtonHeight = 68;
    private const int IconSize = 32;

    private readonly GroupBox _group = new() { Text = "Avvio Veloce", Dock = DockStyle.Fill, Padding = new Padding(6, 2, 6, 4) };
    private readonly FlowLayoutPanel _flow = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
    private readonly Button _addButton = new() { Text = "＋ Aggiungi", Width = ButtonWidth, Height = ButtonHeight, Margin = new Padding(4) };
    private readonly ContextMenuStrip _contextMenu = new();
    private readonly ToolTip _toolTip = new();
    private readonly List<Image> _images = [];

    public QuickLaunchPanel()
    {
        var edit = new ToolStripMenuItem("Modifica…");
        var remove = new ToolStripMenuItem("Rimuovi");
        edit.Click += (_, _) => RaiseForSource(ShortcutEditRequested);
        remove.Click += (_, _) => RaiseForSource(ShortcutRemoveRequested);
        _contextMenu.Items.AddRange([edit, remove]);

        _addButton.Click += (_, _) => AddRequested?.Invoke(this, EventArgs.Empty);
        _toolTip.SetToolTip(_addButton, "Crea un nuovo pulsante di avvio veloce");

        _flow.Controls.Add(_addButton);
        _group.Controls.Add(_flow);
        Controls.Add(_group);
    }

    public event EventHandler? AddRequested;
    public event EventHandler<string>? ShortcutInvoked;
    public event EventHandler<string>? ShortcutEditRequested;
    public event EventHandler<string>? ShortcutRemoveRequested;

    public void SetShortcuts(IReadOnlyList<QuickLaunchItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _flow.SuspendLayout();
        try
        {
            foreach (var old in _flow.Controls.OfType<Button>().Where(b => !ReferenceEquals(b, _addButton)).ToList())
            {
                _flow.Controls.Remove(old);
                _toolTip.SetToolTip(old, null);
                old.Dispose();
            }
            foreach (var image in _images) image.Dispose();
            _images.Clear();

            foreach (var item in items) _flow.Controls.Add(CreateButton(item));

            _flow.Controls.SetChildIndex(_addButton, _flow.Controls.Count - 1); // "Aggiungi" sempre ultimo
        }
        finally
        {
            _flow.ResumeLayout(performLayout: true);
        }
    }

    private Button CreateButton(QuickLaunchItem item)
    {
        var image = IconLoader.TryLoad(item.Shortcut.IconPath, IconSize) ?? IconLoader.CreateInitialIcon(item.Shortcut.Name, IconSize);
        _images.Add(image);

        var button = new Button
        {
            Text = item.Shortcut.Name,
            Image = image,
            ImageAlign = ContentAlignment.TopCenter,
            TextAlign = ContentAlignment.BottomCenter,
            TextImageRelation = TextImageRelation.ImageAboveText,
            AutoEllipsis = true,
            Width = ButtonWidth,
            Height = ButtonHeight,
            Margin = new Padding(4),
            Tag = item.Shortcut.Id,
            Enabled = item.IsAvailable,
            ContextMenuStrip = _contextMenu,
        };
        button.Click += (_, _) => ShortcutInvoked?.Invoke(this, item.Shortcut.Id);
        _toolTip.SetToolTip(button, item.IsAvailable
            ? $"{item.Shortcut.Name} → {item.Shortcut.ScriptId}"
            : $"Script '{item.Shortcut.ScriptId}' non trovato nel catalogo");
        return button;
    }

    private void RaiseForSource(EventHandler<string>? handler)
    {
        if (_contextMenu.SourceControl is Button { Tag: string id }) handler?.Invoke(this, id);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var image in _images) image.Dispose();
            _images.Clear();
            _contextMenu.Dispose();
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
