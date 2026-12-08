using System.Drawing;
using System.Windows.Forms;
using GeoDesktop.UI.Controls;

namespace GeoDesktop.UI.Views;

partial class MainForm
{
    private System.ComponentModel.IContainer components = null;

    private MenuStrip _menu;
    private QuickLaunchPanel _quickLaunch;
    private Panel _topPanel;
    private Panel _consolePanel;
    private ListViewScriptSelector _listSelector = new();
    private MenuScriptSelector _menuSelector = new();
    private Button _runButton;
    private Button _stopButton;
    private RichTextBox _console;
    private StatusStrip _status;
    private ToolStripStatusLabel _statusLabel;
    private ToolStripProgressBar _progress;
    private ToolStripMenuItem _consoleMenuItem;
    private FlowLayoutPanel _actionBar;

    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        _menu = new MenuStrip();
        _quickLaunch = new QuickLaunchPanel();
        _topPanel = new Panel();
        _actionBar = new FlowLayoutPanel();
        _runButton = new Button();
        _stopButton = new Button();
        _consolePanel = new Panel();
        _console = new RichTextBox();
        _status = new StatusStrip();
        _statusLabel = new ToolStripStatusLabel();
        _progress = new ToolStripProgressBar();
        _consoleMenuItem = new ToolStripMenuItem();
        _topPanel.SuspendLayout();
        _actionBar.SuspendLayout();
        _consolePanel.SuspendLayout();
        _status.SuspendLayout();
        SuspendLayout();
        // 
        // _menu
        // 
        _menu.Location = new Point(0, 0);
        _menu.Name = "_menu";
        _menu.Size = new Size(1122, 24);
        _menu.TabIndex = 4;
        // 
        // _quickLaunch
        // 
        _quickLaunch.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _quickLaunch.Location = new Point(273, 27);
        _quickLaunch.Name = "_quickLaunch";
        _quickLaunch.Size = new Size(843, 457);
        _quickLaunch.TabIndex = 2;
        // 
        // _topPanel
        // 
        _topPanel.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
        _topPanel.Controls.Add(_actionBar);
        _topPanel.Location = new Point(0, 27);
        _topPanel.Name = "_topPanel";
        _topPanel.Padding = new Padding(6);
        _topPanel.Size = new Size(267, 462);
        _topPanel.TabIndex = 0;
        // 
        // _actionBar
        // 
        _actionBar.AutoSize = true;
        _actionBar.Controls.Add(_runButton);
        _actionBar.Controls.Add(_stopButton);
        _actionBar.Dock = DockStyle.Top;
        _actionBar.Location = new Point(6, 6);
        _actionBar.Name = "_actionBar";
        _actionBar.Padding = new Padding(0, 0, 0, 6);
        _actionBar.Size = new Size(255, 39);
        _actionBar.TabIndex = 0;
        // 
        // _runButton
        // 
        _runButton.AutoSize = true;
        _runButton.Enabled = false;
        _runButton.Location = new Point(3, 3);
        _runButton.Name = "_runButton";
        _runButton.Size = new Size(75, 27);
        _runButton.TabIndex = 0;
        _runButton.Text = "▶ Avvia";
        // 
        // _stopButton
        // 
        _stopButton.AutoSize = true;
        _stopButton.Enabled = false;
        _stopButton.Location = new Point(84, 3);
        _stopButton.Name = "_stopButton";
        _stopButton.Size = new Size(100, 27);
        _stopButton.TabIndex = 1;
        _stopButton.Text = "■ Ferma tutto";
        // 
        // _consolePanel
        // 
        _consolePanel.Controls.Add(_console);
        _consolePanel.Dock = DockStyle.Bottom;
        _consolePanel.Location = new Point(0, 490);
        _consolePanel.Name = "_consolePanel";
        _consolePanel.Padding = new Padding(6, 0, 6, 6);
        _consolePanel.Size = new Size(1122, 110);
        _consolePanel.TabIndex = 1;
        // 
        // _console
        // 
        _console.BackColor = SystemColors.Window;
        _console.DetectUrls = false;
        _console.Dock = DockStyle.Fill;
        _console.Font = new Font("Consolas", 9F);
        _console.HideSelection = false;
        _console.Location = new Point(6, 0);
        _console.Name = "_console";
        _console.ReadOnly = true;
        _console.Size = new Size(1110, 104);
        _console.TabIndex = 0;
        _console.Text = "";
        _console.WordWrap = false;
        // 
        // _status
        // 
        _status.Items.AddRange(new ToolStripItem[] { _statusLabel, _progress });
        _status.Location = new Point(0, 600);
        _status.Name = "_status";
        _status.Size = new Size(1122, 22);
        _status.TabIndex = 3;
        // 
        // _statusLabel
        // 
        _statusLabel.Name = "_statusLabel";
        _statusLabel.Size = new Size(1107, 17);
        _statusLabel.Spring = true;
        _statusLabel.Text = "Avvio…";
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        // 
        // _progress
        // 
        _progress.Name = "_progress";
        _progress.Size = new Size(100, 16);
        _progress.Visible = false;
        // 
        // _consoleMenuItem
        // 
        _consoleMenuItem.Checked = true;
        _consoleMenuItem.CheckOnClick = true;
        _consoleMenuItem.CheckState = CheckState.Checked;
        _consoleMenuItem.Name = "_consoleMenuItem";
        _consoleMenuItem.ShortcutKeys = Keys.Control | Keys.J;
        _consoleMenuItem.Size = new Size(32, 19);
        _consoleMenuItem.Text = "&Console visibile";
        // 
        // MainForm
        // 
        ClientSize = new Size(1122, 622);
        Controls.Add(_topPanel);
        Controls.Add(_consolePanel);
        Controls.Add(_quickLaunch);
        Controls.Add(_status);
        Controls.Add(_menu);
        MainMenuStrip = _menu;
        Name = "MainForm";
        _topPanel.ResumeLayout(false);
        _topPanel.PerformLayout();
        _actionBar.ResumeLayout(false);
        _actionBar.PerformLayout();
        _consolePanel.ResumeLayout(false);
        _status.ResumeLayout(false);
        _status.PerformLayout();
        ResumeLayout(false);
        PerformLayout();
    }
}