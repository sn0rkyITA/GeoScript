using GeoDesktop.UI.Controls;

namespace GeoDesktop.UI.Views;

internal sealed partial class IconPickerDialog : Form
{
    private const int TileSize = 48;

    private readonly ListView _grid = new()
    {
        Dock = DockStyle.Fill,
        View = View.LargeIcon,
        MultiSelect = false,
        HideSelection = false,
    };
    private readonly ImageList _images = new()
    {
        ColorDepth = ColorDepth.Depth32Bit,
        ImageSize = new Size(TileSize, TileSize),
    };
    private readonly List<Image> _ownedImages = [];
    private readonly Label _emptyLabel = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        Visible = false,
    };

    public string? SelectedIconPath { get; private set; }

    public IconPickerDialog(string iconsDirectory)
    {
        Text = "Scegli icona da Assets\\Icons";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 320);

        _grid.LargeImageList = _images;
        _grid.ItemActivate += (_, _) => ConfirmSelection();

        var ok = new Button { Text = "OK", Width = 90 };
        var cancel = new Button { Text = "Annulla", Width = 90, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => ConfirmSelection();

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 6, 8, 6),
        };
        buttons.Controls.AddRange([cancel, ok]);

        Controls.Add(_grid);
        Controls.Add(_emptyLabel);
        Controls.Add(buttons);

        AcceptButton = ok;
        CancelButton = cancel;

        LoadIcons(iconsDirectory);
    }

    private void LoadIcons(string iconsDirectory)
    {
        Directory.CreateDirectory(iconsDirectory);

        var files = Directory.EnumerateFiles(iconsDirectory)
            .Where(f =>
                string.Equals(Path.GetExtension(f), ".png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetExtension(f), ".ico", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
        {
            _grid.Visible = false;
            _emptyLabel.Visible = true;
            _emptyLabel.Text = $"Nessun file .png o .ico trovato in:\n{iconsDirectory}";
            return;
        }

        _grid.BeginUpdate();
        try
        {
            foreach (var file in files)
            {
                var img = IconLoader.TryLoad(file, TileSize);
                if (img is null) continue;

                _ownedImages.Add(img);
                var key = file;
                _images.Images.Add(key, img);

                var label = Path.GetFileNameWithoutExtension(file);
                _grid.Items.Add(new ListViewItem(label)
                {
                    ImageKey = key,
                    Tag = file,
                    ToolTipText = file,
                });
            }

            if (_grid.Items.Count > 0)
            {
                _grid.Items[0].Selected = true;
            }
        }
        finally
        {
            _grid.EndUpdate();
        }
    }

    private void ConfirmSelection()
    {
        if (_grid.SelectedItems.Count == 0 || _grid.SelectedItems[0].Tag is not string path)
        {
            MessageBox.Show(this, "Seleziona un'icona dall'elenco.", "GeoDesktop", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        SelectedIconPath = path;
        DialogResult = DialogResult.OK;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _grid.Dispose();
            _images.Dispose();
            foreach (var img in _ownedImages) img.Dispose();
            _ownedImages.Clear();
        }
        base.Dispose(disposing);
    }
}