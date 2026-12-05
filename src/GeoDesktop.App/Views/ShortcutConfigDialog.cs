using GeoDesktop.Core.Catalog;
using GeoDesktop.UI.Controls;

namespace GeoDesktop.UI.Views;

public sealed class ShortcutConfigDialog : Form
{
    private readonly ComboBox _scriptCombo = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _nameBox = new() { Dock = DockStyle.Fill, MaxLength = ShortcutDraft.MaxNameLength };
    private readonly TextBox _iconBox = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly PictureBox _preview = new() { Size = new Size(40, 40), SizeMode = PictureBoxSizeMode.CenterImage, BorderStyle = BorderStyle.FixedSingle };
    private readonly Label _errorLabel = new() { Dock = DockStyle.Fill, ForeColor = Color.Firebrick, AutoSize = false };
    private bool _nameEdited;
    private bool _settingName;

    public ShortcutConfigDialog(IReadOnlyList<ScriptInfo> scripts, ShortcutDraft? initial)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        Text = initial is null ? "Nuovo pulsante di Avvio Veloce" : "Modifica pulsante";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 260);

        foreach (var script in scripts) _scriptCombo.Items.Add(new ScriptEntry(script));
        BuildLayout();
        LoadInitial(initial);
    }

    public ShortcutDraft? Result { get; private set; }

    private void BuildLayout()
    {
        var gallery = new Button { Text = "Galleria…", AutoSize = true };
        var browse = new Button { Text = "Sfoglia…", AutoSize = true };
        var clear = new Button { Text = "Rimuovi", AutoSize = true };
        gallery.Click += (_, _) => PickFromAssetsIcons();
        browse.Click += (_, _) => BrowseIcon();
        clear.Click += (_, _) => SetIcon(null);

        var iconRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        iconRow.Controls.AddRange([_preview, gallery, browse, clear]);

        var ok = new Button { Text = "OK", Width = 90 };
        var cancel = new Button { Text = "Annulla", Width = 90, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => Confirm();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, ok]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        layout.Controls.Add(new Label { Text = "Script", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(_scriptCombo, 1, 0);
        layout.Controls.Add(new Label { Text = "Nome pulsante", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(_nameBox, 1, 1);
        
        layout.Controls.Add(new Label { Text = "Icona", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        var iconPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        iconPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        iconPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        iconPanel.Controls.Add(iconRow, 0, 0);
        iconPanel.Controls.Add(_iconBox, 0, 1);
        layout.Controls.Add(iconPanel, 1, 2);

        layout.Controls.Add(_errorLabel, 1, 3);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);

        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        _scriptCombo.SelectedIndexChanged += (_, _) => SuggestName();
        _nameBox.TextChanged += (_, _) => { if (!_settingName) _nameEdited = true; };
    }

    private void LoadInitial(ShortcutDraft? initial)
    {
        if (initial is null)
        {
            if (_scriptCombo.Items.Count > 0) _scriptCombo.SelectedIndex = 0;
            return;
        }

        var index = _scriptCombo.Items.Cast<ScriptEntry>().ToList()
            .FindIndex(e => string.Equals(e.Script.Id, initial.ScriptId, StringComparison.OrdinalIgnoreCase));
        _scriptCombo.SelectedIndex = index;
        _settingName = true;
        _nameBox.Text = initial.Name ?? string.Empty;
        _settingName = false;
        _nameEdited = true;
        SetIcon(initial.IconPath);
    }

    private void PickFromAssetsIcons()
    {
        var iconsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons");
        using var picker = new IconPickerDialog(iconsDir);
        if (picker.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(picker.SelectedIconPath))
        {
            SetIcon(picker.SelectedIconPath);
        }
    }

    private void SuggestName()
    {
        if (_nameEdited || _scriptCombo.SelectedItem is not ScriptEntry entry) return;
        _settingName = true;
        _nameBox.Text = entry.Script.DisplayName.Length > ShortcutDraft.MaxNameLength
            ? entry.Script.DisplayName[..ShortcutDraft.MaxNameLength]
            : entry.Script.DisplayName;
        _settingName = false;
    }

    private void BrowseIcon()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Scegli un'icona",
            Filter = "Icone (*.ico;*.png)|*.ico;*.png",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) SetIcon(dialog.FileName);
    }

    private void SetIcon(string? path)
    {
        _iconBox.Text = path ?? string.Empty;
        var old = _preview.Image;
        _preview.Image = IconLoader.TryLoad(path, 32) ?? IconLoader.CreateInitialIcon(_nameBox.Text, 32);
        old?.Dispose();
    }

    private void Confirm()
    {
        var draft = new ShortcutDraft(
            _nameBox.Text.Trim(),
            (_scriptCombo.SelectedItem as ScriptEntry)?.Script.Id,
            string.IsNullOrWhiteSpace(_iconBox.Text) ? null : _iconBox.Text);

        var error = draft.Validate();
        if (error is not null)
        {
            _errorLabel.Text = error;
            return;
        }
        Result = draft;
        DialogResult = DialogResult.OK;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _preview.Image?.Dispose();
        base.Dispose(disposing);
    }

    private sealed record ScriptEntry(ScriptInfo Script)
    {
        public override string ToString() => Script.DisplayName;
    }
}