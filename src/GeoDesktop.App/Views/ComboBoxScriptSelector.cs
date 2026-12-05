using GeoDesktop.Core.Catalog;

namespace GeoDesktop.UI.Views;

public sealed class ComboBoxScriptSelector : IScriptSelectorView
{
    private readonly ComboBox _combo = new()
    {
        Dock = DockStyle.Top,
        DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(Entry.Text),
        IntegralHeight = false,
        Margin = new Padding(0, 0, 0, 6),
    };
    private bool _updating;

    public ComboBoxScriptSelector()
    {
        _combo.SelectedIndexChanged += (_, _) => { if (!_updating) SelectionChanged?.Invoke(this, EventArgs.Empty); };
        _combo.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            ScriptActivated?.Invoke(this, EventArgs.Empty);
        };
    }

    public Control? HostControl => _combo;
    public ToolStripItem? MenuItem => null;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ScriptActivated;

    public string? SelectedScriptId
    {
        get => (_combo.SelectedItem as Entry)?.Id;
        set
        {
            var index = _combo.Items.Cast<Entry>().ToList()
                .FindIndex(e => string.Equals(e.Id, value, StringComparison.OrdinalIgnoreCase));
            _combo.SelectedIndex = index;
        }
    }

    public void SetScripts(IReadOnlyList<ScriptInfo> scripts)
    {
        var previous = SelectedScriptId;
        _updating = true;
        try
        {
            _combo.BeginUpdate();
            _combo.Items.Clear();
            foreach (var script in scripts) _combo.Items.Add(new Entry(script.Id, script.DisplayName));
            SelectedScriptId = previous;
            if (_combo.SelectedIndex < 0 && _combo.Items.Count > 0) _combo.SelectedIndex = 0;
        }
        finally
        {
            _combo.EndUpdate();
            _updating = false;
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetEnabled(bool enabled) => _combo.Enabled = enabled;

    public void Dispose() => _combo.Dispose();

    private sealed record Entry(string Id, string Text);
}
