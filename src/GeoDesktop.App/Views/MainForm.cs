using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Presentation;
using GeoDesktop.UI.Controls;

namespace GeoDesktop.UI.Views;

public sealed partial class MainForm : Form, IMainView
{
    private const int ConsoleMaxChars = 400_000;
    private const int ConsoleTrimToChars = 300_000;
    private const int FlushBatchSize = 500;

    private readonly List<ToolStripItem> _busyDisabledItems = [];
    private readonly ConcurrentQueue<(string Text, ConsoleLineKind Kind)> _pendingLines = new();
    private int _flushScheduled;

    private IReadOnlyList<ScriptInfo> _scripts = [];
    private Dictionary<string, string?> _shortcutIconsByScriptId = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;
    private bool _running;

    private readonly ToolStripMenuItem _userFolderMenuItem = new("Cartella &Utente…");
    private readonly ToolStripMenuItem _clearUserFolderMenuItem = new("Ri&muovi Cartella Utente") { Enabled = false };
    private string? _userFolderPath;

    public MainForm()
    {
        InitializeComponent();

        var listControl = _listSelector.HostControl;
        if (listControl != null)
        {
            listControl.Dock = DockStyle.Fill;
            _topPanel.Controls.Add(listControl);
            _topPanel.Controls.SetChildIndex(listControl, 0);
        }

        Text = "GeoScript - A GeoDesktop Python Launcher";
        MinimumSize = new Size(720, 500);
        ClientSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Application;

        _listSelector.SelectionChanged += OnSelectorSelectionChanged;
        _listSelector.ScriptActivated += OnSelectorActivated;
        _listSelector.OpenInEditorRequested += (_, id) => OpenInEditorRequested?.Invoke(this, id);
        _menuSelector.SelectionChanged += OnSelectorSelectionChanged;
        _menuSelector.ScriptActivated += OnSelectorActivated;

        _runButton.Click += (_, _) => RunRequested?.Invoke(this, EventArgs.Empty);
        _stopButton.Click += (_, _) => StopRequested?.Invoke(this, EventArgs.Empty);
        _consoleMenuItem.CheckedChanged += (_, _) => _consolePanel.Visible = _consoleMenuItem.Checked;
        Shown += (_, _) => ViewLoaded?.Invoke(this, EventArgs.Empty);

        _quickLaunch.AddRequested += (_, _) => AddShortcutRequested?.Invoke(this, EventArgs.Empty);
        _quickLaunch.ShortcutInvoked += (_, id) => ShortcutInvoked?.Invoke(this, id);
        _quickLaunch.ShortcutEditRequested += (_, id) => ShortcutEditRequested?.Invoke(this, id);
        _quickLaunch.ShortcutRemoveRequested += (_, id) => ShortcutRemoveRequested?.Invoke(this, id);

        EnableDragAndDrop();

        BuildMenu();
        UpdateControlState();
    }

    public event EventHandler? ViewLoaded;
    public event EventHandler? RunRequested;
    public event EventHandler? StopRequested;
    public event EventHandler? RefreshCatalogRequested;
    public event EventHandler? RepairRuntimeRequested;
    public event EventHandler? OpenScriptsFolderRequested;
    public event EventHandler? ChooseUserFolderRequested;
    public event EventHandler? ClearUserFolderRequested;
    public event EventHandler<string>? OpenInEditorRequested;
    public event EventHandler? AddShortcutRequested;
    public event EventHandler<string>? ShortcutInvoked;
    public event EventHandler<string>? ShortcutEditRequested;
    public event EventHandler<string>? ShortcutRemoveRequested;

    /// <summary>Percorsi (file .py o cartelle) trascinati sul form. Il presenter decide la politica.</summary>
    public event EventHandler<IReadOnlyList<string>>? ScriptsDropped;

    public event EventHandler<CancelEventArgs>? ClosingRequested;

    public string? SelectedScriptId => _listSelector.SelectedScriptId;

    public void SetScripts(IReadOnlyList<ScriptInfo> scripts) => OnUi(() =>
    {
        var previous = _listSelector.SelectedScriptId;
        _scripts = scripts;
        _listSelector.SetScripts(scripts);
        _listSelector.SetShortcutIcons(_shortcutIconsByScriptId);
        _menuSelector.SetScripts(scripts);
        var keep = scripts.Any(s => string.Equals(s.Id, previous, StringComparison.OrdinalIgnoreCase)) ? previous : scripts.FirstOrDefault()?.Id;
        _listSelector.SelectedScriptId = keep;
        _menuSelector.SelectedScriptId = keep;
        UpdateControlState();
    });

    public void SetShortcuts(IReadOnlyList<QuickLaunchItem> items) => OnUi(() =>
    {
        _shortcutIconsByScriptId = items
            .Where(i => !string.IsNullOrWhiteSpace(i.Shortcut.ScriptId) && !string.IsNullOrWhiteSpace(i.IconFullPath))
            .GroupBy(i => i.Shortcut.ScriptId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().IconFullPath, StringComparer.OrdinalIgnoreCase);

        _quickLaunch.SetShortcuts(items);
        _listSelector.SetShortcutIcons(_shortcutIconsByScriptId);
    });

    public void AppendConsole(string text, ConsoleLineKind kind)
    {
        _pendingLines.Enqueue((text, kind));
        ScheduleFlush();
    }

    public void SetStatus(string text) => OnUi(() => _statusLabel.Text = text);

    public void SetProgress(double? fraction) => OnUi(() =>
    {
        if (fraction is null) { _progress.Visible = false; return; }
        _progress.Visible = true;
        _progress.Value = (int)Math.Round(Math.Clamp(fraction.Value, 0, 1) * 100);
    });

    public void SetBusy(bool busy) => OnUi(() => { _busy = busy; UpdateControlState(); });
    public void SetRunning(bool anyScriptRunning) => OnUi(() => { _running = anyScriptRunning; UpdateControlState(); });
    public void ShowError(string message) => OnUi(() => MessageBox.Show(this, message, "GeoDesktop", MessageBoxButtons.OK, MessageBoxIcon.Error));
    public void ShowInfo(string message) => OnUi(() => MessageBox.Show(this, message, "GeoDesktop", MessageBoxButtons.OK, MessageBoxIcon.Information));
    public bool Confirm(string message) => OnUiResult(() => MessageBox.Show(this, message, "GeoDesktop", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);

    public ShortcutDraft? ShowShortcutDialog(IReadOnlyList<ScriptInfo> scripts, ShortcutDraft? initial) => OnUiResult(() =>
    {
        using var dialog = new ShortcutConfigDialog(scripts, initial);
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Result : null;
    });

    public void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            ShowError($"Impossibile aprire la cartella: {ex.Message}");
        }
    }

    public string? ShowEditorDialog() => OnUiResult(() =>
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Seleziona notepad++.exe",
            Filter = "Eseguibili (*.exe)|*.exe",
            CheckFileExists = true,
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    });

    public string? ShowFolderDialog(string? initialPath) => OnUiResult(() =>
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Scegli la Cartella Utente: una sottocartella per ogni script Python",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath)) dialog.InitialDirectory = initialPath;
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
    });

    public void SetUserFolderInfo(string? path, bool isAvailable) => OnUi(() =>
    {
        _userFolderPath = path;
        _userFolderMenuItem.ToolTipText = path is null
            ? "Nessuna Cartella Utente impostata"
            : isAvailable ? path : $"{path} (non raggiungibile)";
        UpdateControlState();
    });

    public void Post(Action action) => OnUi(action, forcePost: true);
    public void CloseView() => OnUi(Close, forcePost: true);

    private void BuildMenu()
    {
        var exit = new ToolStripMenuItem("&Esci", null, (_, _) => Close());
        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.Add(exit);

        var run = new ToolStripMenuItem("&Avvia selezionato", null, (_, _) => RunRequested?.Invoke(this, EventArgs.Empty)) { ShortcutKeys = Keys.F5 };
        var stop = new ToolStripMenuItem("&Ferma tutto", null, (_, _) => StopRequested?.Invoke(this, EventArgs.Empty)) { ShortcutKeys = Keys.Shift | Keys.F5 };
        var refresh = new ToolStripMenuItem("A&ggiorna catalogo", null, (_, _) => RefreshCatalogRequested?.Invoke(this, EventArgs.Empty)) { ShortcutKeys = Keys.Control | Keys.R };
        var openFolder = new ToolStripMenuItem("Apri cartella &scripts", null, (_, _) => OpenScriptsFolderRequested?.Invoke(this, EventArgs.Empty));

        var scriptMenu = new ToolStripMenuItem("&Script");
        scriptMenu.DropDownItems.AddRange([run, stop, new ToolStripSeparator(), _menuSelector.MenuItem!, new ToolStripSeparator(), refresh, openFolder]);
        _busyDisabledItems.AddRange([run, refresh]);

        var repair = new ToolStripMenuItem("&Ripara runtime Python…", null, (_, _) => RepairRuntimeRequested?.Invoke(this, EventArgs.Empty));
        var tools = new ToolStripMenuItem("S&trumenti");
        _userFolderMenuItem.Click += (_, _) => ChooseUserFolderRequested?.Invoke(this, EventArgs.Empty);
        _clearUserFolderMenuItem.Click += (_, _) => ClearUserFolderRequested?.Invoke(this, EventArgs.Empty);
        tools.DropDownItems.AddRange([_consoleMenuItem, new ToolStripSeparator(), _userFolderMenuItem, _clearUserFolderMenuItem, new ToolStripSeparator(), repair]);
        _busyDisabledItems.AddRange([repair, _userFolderMenuItem]);

        var about = new ToolStripMenuItem("&Informazioni su GeoDesktop", null, (_, _) =>
            MessageBox.Show(this, $"GeoDesktop {Application.ProductVersion}\nLauncher portable per script Python.", "Informazioni", MessageBoxButtons.OK, MessageBoxIcon.Information));
        var help = new ToolStripMenuItem("?");
        help.DropDownItems.Add(about);

        _menu.Items.AddRange([file, scriptMenu, tools, help]);
    }

    // ---------------------------------------------------------------------
    //  DRAG & DROP
    // ---------------------------------------------------------------------

    private void EnableDragAndDrop()
    {
        AllowDrop = true;
        DragEnter += OnDragEnterOrOver;
        DragOver += OnDragEnterOrOver;
        DragDrop += OnDragDrop;
        DragLeave += OnDragLeave;

        AttachDropHandlers(_topPanel);
        AttachDropHandlers(_quickLaunch);
        AttachDropHandlers(_consolePanel);
        AttachDropHandlers(_console);
        if (_listSelector.HostControl is { } listControl) AttachDropHandlers(listControl);
    }

    private void AttachDropHandlers(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += OnDragEnterOrOver;
        control.DragOver += OnDragEnterOrOver;
        control.DragDrop += OnDragDrop;
        control.DragLeave += OnDragLeave;
    }

    private void OnDragEnterOrOver(object? sender, DragEventArgs e)
    {
        if (_busy || e.Data is null || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        var hasValid = paths is not null && paths.Any(IsValidDropTarget);
        e.Effect = hasValid ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDragLeave(object? sender, EventArgs e)
    {
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (_busy || e.Data is null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        var valid = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(SafeGetFullPath)
            .Where(p => p is not null)
            .Select(p => p!)
            .Where(IsValidDropTarget)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (valid.Count == 0) return;

        if (sender is Control c && c == _listSelector.HostControl && valid.Count == 1)
        {
            var match = _scripts.FirstOrDefault(s =>
                string.Equals(Path.GetFullPath(s.Directory), valid[0], StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFullPath(s.EntryPoint), valid[0], StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                _listSelector.SelectedScriptId = match.Id;
                _menuSelector.SelectedScriptId = match.Id;
                UpdateControlState();
                return;
            }
        }

        ScriptsDropped?.Invoke(this, valid);
    }

    private static bool IsValidDropTarget(string path)
    {
        try
        {
            if (Directory.Exists(path)) return true;
            return File.Exists(path) && string.Equals(Path.GetExtension(path), ".py", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? SafeGetFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    // ---------------------------------------------------------------------
    //  FINE DRAG & DROP
    // ---------------------------------------------------------------------

    private void OnSelectorSelectionChanged(object? sender, EventArgs e)
    {
        if (sender is IScriptSelectorView source)
        {
            var id = source.SelectedScriptId;
            if (_listSelector.SelectedScriptId != id) _listSelector.SelectedScriptId = id;
            if (_menuSelector.SelectedScriptId != id) _menuSelector.SelectedScriptId = id;
        }
        UpdateControlState();
    }

    private void OnSelectorActivated(object? sender, EventArgs e)
    {
        if (!_busy) RunRequested?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateControlState()
    {
        _runButton.Enabled = !_busy && !string.IsNullOrEmpty(_listSelector.SelectedScriptId);
        _stopButton.Enabled = _running;
        _quickLaunch.Enabled = !_busy;
        _listSelector.SetEnabled(!_busy);
        _menuSelector.SetEnabled(!_busy);
        foreach (var item in _busyDisabledItems) item.Enabled = !_busy;
        _clearUserFolderMenuItem.Enabled = !_busy && _userFolderPath is not null;
    }

    private void ScheduleFlush()
    {
        if (IsHandleCreated && Interlocked.Exchange(ref _flushScheduled, 1) == 0) OnUi(FlushConsole, forcePost: true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_pendingLines.IsEmpty) ScheduleFlush();
    }

    private void FlushConsole()
    {
        var count = 0;
        while (count < FlushBatchSize && _pendingLines.TryDequeue(out var line))
        {
            AppendConsoleLine(line.Text, line.Kind);
            count++;
        }
        TrimConsole();
        _console.SelectionStart = _console.TextLength;
        _console.ScrollToCaret();

        if (!_pendingLines.IsEmpty) { OnUi(FlushConsole, forcePost: true); return; }
        Interlocked.Exchange(ref _flushScheduled, 0);
        if (!_pendingLines.IsEmpty) ScheduleFlush();
    }

    private void AppendConsoleLine(string text, ConsoleLineKind kind)
    {
        if (kind == ConsoleLineKind.Error && !_consoleMenuItem.Checked) _consoleMenuItem.Checked = true;
        _console.SelectionStart = _console.TextLength;
        _console.SelectionLength = 0;
        _console.SelectionColor = kind switch
        {
            ConsoleLineKind.Error => Color.Firebrick,
            ConsoleLineKind.Info => Color.SteelBlue,
            _ => _console.ForeColor,
        };
        _console.AppendText(text + Environment.NewLine);
        _console.SelectionColor = _console.ForeColor;
    }

    private void TrimConsole()
    {
        if (_console.TextLength <= ConsoleMaxChars) return;
        var cut = _console.TextLength - ConsoleTrimToChars;
        var lineEnd = _console.Text.IndexOf('\n', cut);
        _console.Select(0, lineEnd < 0 ? cut : lineEnd + 1);
        _console.SelectedText = string.Empty;
    }

    private void OnUi(Action action, bool forcePost = false)
    {
        if (IsDisposed || Disposing) return;
        if (!InvokeRequired && !forcePost) { action(); return; }
        if (!IsHandleCreated) return;
        try { BeginInvoke(action); } catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
    }

    private T OnUiResult<T>(Func<T> func) => InvokeRequired ? (T)Invoke(func) : func();

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing))
        {
            var args = new CancelEventArgs();
            ClosingRequested?.Invoke(this, args);
            if (args.Cancel) e.Cancel = true;
        }
        base.OnFormClosing(e);
    }
}