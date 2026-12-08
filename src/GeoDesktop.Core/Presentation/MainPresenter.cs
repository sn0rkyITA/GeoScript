using System.ComponentModel;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Environment;
using GeoDesktop.Core.Execution;
using GeoDesktop.Core.Infrastructure;

namespace GeoDesktop.Core.Presentation;

public sealed class MainPresenter : IDisposable
{
    private readonly IMainView _view;
    private readonly IPythonEnvironmentManager _environment;
    private readonly IScriptCatalogService _catalog;
    private readonly IShortcutManager _shortcuts;
    private readonly IDependencyProvisioner _provisioner;
    private readonly IScriptRunner _runner;
    private readonly ISettingsStore _settings;
    private readonly IEditorLauncher _editor;
    private readonly AppPaths _paths;
    private readonly IAppLogger _logger;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _provisionGate = new(1, 1);
    private bool _shutdownStarted;
    private bool _shutdownCompleted;
    private bool _disposed;

    public MainPresenter(
        IMainView view,
        IPythonEnvironmentManager environment,
        IScriptCatalogService catalog,
        IShortcutManager shortcuts,
        IDependencyProvisioner provisioner,
        IScriptRunner runner,
        ISettingsStore settings,
        IEditorLauncher editor,
        AppPaths paths,
        IAppLogger logger)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
        _provisioner = provisioner ?? throw new ArgumentNullException(nameof(provisioner));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _view.ViewLoaded += (_, _) => RunSafe(InitializeAsync, "Inizializzazione");
        _view.RunRequested += (_, _) => RunSafe(RunSelectedAsync, "Esecuzione");
        _view.StopRequested += (_, _) => RunSafe(StopAllAsync, "Arresto");
        _view.RefreshCatalogRequested += (_, _) => RunSafe(() => { _catalog.Refresh(); return Task.CompletedTask; }, "Aggiornamento catalogo");
        _view.RepairRuntimeRequested += (_, _) => RunSafe(RepairRuntimeAsync, "Riparazione runtime");
        _view.OpenScriptsFolderRequested += (_, _) => _view.OpenFolder(_paths.ScriptsDirectory);
        _view.ChooseUserFolderRequested += (_, _) => RunSafe(() => { ChooseUserFolder(); return Task.CompletedTask; }, "Cartella Utente");
        _view.ClearUserFolderRequested += (_, _) => RunSafe(() => { ClearUserFolder(); return Task.CompletedTask; }, "Cartella Utente");
        _view.OpenInEditorRequested += (_, id) => RunSafe(() => { OpenInEditor(id); return Task.CompletedTask; }, "Apri nell'editor");
        _view.AddShortcutRequested += (_, _) => RunSafe(() => { AddShortcut(); return Task.CompletedTask; }, "Nuovo pulsante");
        _view.ShortcutInvoked += (_, id) => RunSafe(() => RunShortcutAsync(id), "Avvio veloce");
        _view.ShortcutEditRequested += (_, id) => RunSafe(() => { EditShortcut(id); return Task.CompletedTask; }, "Modifica pulsante");
        _view.ShortcutRemoveRequested += (_, id) => RunSafe(() => { RemoveShortcut(id); return Task.CompletedTask; }, "Rimozione pulsante");
        _view.ScriptsDropped += (_, paths) => RunSafe(() => { HandleScriptsDropped(paths); return Task.CompletedTask; }, "Drag & drop");
        _view.ClosingRequested += OnClosingRequested;

        _runner.OutputReceived += OnScriptOutput;
        _catalog.CatalogChanged += OnCatalogChanged;
        _shortcuts.Changed += OnShortcutsChanged;
    }

    public async Task InitializeAsync()
    {
        _view.SetBusy(true);
        try
        {
            _shortcuts.Load();
            _settings.Load();
            _catalog.SetUserFolder(_settings.Current.UserFolder);
            _catalog.Start();
            RefreshCatalogView();
            UpdateUserFolderInfo();
            WarnIfUserFolderUnavailable();

            if (await EnsureRuntimeAsync(repair: false).ConfigureAwait(true))
            {
                await ProvisionAllAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            _view.SetBusy(false);
        }
    }

    private async Task<bool> EnsureRuntimeAsync(bool repair)
    {
        var progress = new DirectProgress<BootstrapProgress>(p =>
        {
            _view.SetStatus(p.Message);
            _view.SetProgress(p.Fraction);
        });
        try
        {
            if (repair) await _environment.RepairRuntimeAsync(progress, _lifetime.Token).ConfigureAwait(true);
            else await _environment.EnsureRuntimeAsync(progress, _lifetime.Token).ConfigureAwait(true);
            _view.SetStatus("Runtime Python pronto");
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Error("Runtime Python non disponibile.", ex);
            _view.AppendConsole($"Runtime Python non disponibile: {ex.Message}", ConsoleLineKind.Error);
            _view.SetStatus("Runtime non disponibile (verificare la connessione e usare Strumenti › Ripara runtime)");
            return false;
        }
        finally
        {
            _view.SetProgress(null);
        }
    }

    private async Task RepairRuntimeAsync()
    {
        if (_runner.RunningCount > 0)
        {
            _view.ShowError("Ci sono script in esecuzione: fermali prima di riparare il runtime.");
            return;
        }
        if (!_view.Confirm("Il runtime Python verrà eliminato e riscaricato. Continuare?")) return;

        _view.SetBusy(true);
        try
        {
            if (await EnsureRuntimeAsync(repair: true).ConfigureAwait(true))
            {
                await ProvisionAllAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            _view.SetBusy(false);
        }
    }

    // ------------------------------------------------------- dipendenze

    /// <summary>
    /// Provisioning opportunistico: solo ANALISI, nessuna installazione.
    /// Serve a scaldare la cache dell'analizzatore; l'installazione avviene solo prima di eseguire uno script.
    /// </summary>
    private async Task ProvisionAllAsync()
    {
        if (!_environment.IsRuntimeReady()) return;

        await _provisionGate.WaitAsync(_lifetime.Token).ConfigureAwait(true);
        try
        {
            foreach (var script in _catalog.Scripts)
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                _view.SetStatus($"Analisi dipendenze: {script.DisplayName}…");
                try
                {
                    var result = await _provisioner
                        .ProvisionAsync(script, ProvisioningMode.AnalyzeOnly,
                            new DirectProgress<string>(_view.SetStatus), _lifetime.Token)
                        .ConfigureAwait(true);
                    ReportFailures(script, result);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _logger.Error($"Analisi dipendenze di '{script.Id}' fallita.", ex);
                    _view.AppendConsole($"[{script.DisplayName}] analisi dipendenze fallita: {ex.Message}", ConsoleLineKind.Error);
                }
            }
            _view.SetStatus("Pronto");
        }
        finally
        {
            _provisionGate.Release();
        }
    }

    private void ReportFailures(ScriptInfo script, ProvisioningResult result)
    {
        if (result.IsSatisfied) return;

        if (result.UnresolvedImports.Count > 0)
        {
            _view.AppendConsole(
                $"[{script.DisplayName}] import senza mapping: {string.Join(", ", result.UnresolvedImports)}. " +
                "Aggiungi una voce in package_map.json (es. {\"import_name\": \"distribuzione-pypi\"}).",
                ConsoleLineKind.Error);
        }

        foreach (var conflict in result.Conflicts)
        {
            _view.AppendConsole(
                $"[{script.DisplayName}] conflitto di namespace per '{conflict.ImportModule}': " +
                $"attesa {string.Join(",", conflict.Expected)}, trovata {string.Join(",", conflict.Actual)}.",
                ConsoleLineKind.Error);
        }

        if (result.Failed.Count > 0)
        {
            var details = string.Join(", ", result.Failed.Select(f =>
                f.RequiredVersion is null ? f.Package : $"{f.Package}{f.RequiredVersion}"));

            // Se tra le dipendenze richieste c'è qualcuno con identità assunta, il fallimento
            // è probabilmente dovuto a un nome PyPI diverso dall'import.
            var identityAssumed = result.Required
                .Where(r => r.Outcome == MappingOutcome.IdentityAssumed)
                .Select(r => r.ImportModule)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (identityAssumed.Count > 0)
            {
                _view.AppendConsole(
                    $"[{script.DisplayName}] installazione fallita per: {details}. " +
                    $"Se il pacchetto ha un nome PyPI diverso dall'import ({string.Join(", ", identityAssumed)}), " +
                    "aggiungi una voce in package_map.json (es. {\"webview\": \"pywebview\"}).",
                    ConsoleLineKind.Error);
            }
            else
            {
                _view.AppendConsole(
                    $"[{script.DisplayName}] dipendenze non installate: {details}. " +
                    "L'avvio richiederà l'installazione (serve la rete).",
                    ConsoleLineKind.Error);
            }
        }
    }

    // ------------------------------------------------------ esecuzione

    private Task RunSelectedAsync()
    {
        var id = _view.SelectedScriptId;
        if (string.IsNullOrEmpty(id))
        {
            _view.ShowInfo("Seleziona uno script dal catalogo.");
            return Task.CompletedTask;
        }
        return RunScriptAsync(id);
    }

    private Task RunShortcutAsync(string shortcutId)
    {
        var shortcut = _shortcuts.Shortcuts.FirstOrDefault(s => s.Id == shortcutId);
        if (shortcut is null) return Task.CompletedTask;
        return RunScriptAsync(shortcut.ScriptId);
    }

    public async Task RunScriptAsync(string scriptId)
    {
        if (!_catalog.TryGet(scriptId, out var script))
        {
            _view.ShowError($"Lo script '{scriptId}' non è presente nel catalogo.");
            return;
        }
        if (!_environment.IsRuntimeReady())
        {
            _view.ShowError("Il runtime Python non è pronto. Usa Strumenti › Ripara runtime.");
            return;
        }

        _view.SetStatus($"Preparazione di {script.DisplayName}…");
        ProvisioningResult provisioning;
        try
        {
            provisioning = await _provisioner
                .ProvisionAsync(script, ProvisioningMode.Full,
                    new DirectProgress<string>(_view.SetStatus), _lifetime.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Error($"Preparazione di '{script.Id}' fallita.", ex);
            _view.AppendConsole($"[{script.DisplayName}] preparazione fallita: {ex.Message}", ConsoleLineKind.Error);
            _view.SetStatus("Pronto");
            return;
        }

        if (!provisioning.IsSatisfied)
        {
            ReportFailures(script, provisioning);
            _view.AppendConsole($"[{script.DisplayName}] avvio annullato.", ConsoleLineKind.Error);
            _view.SetStatus("Pronto");
            return;
        }

        _view.AppendConsole($"▶ {script.DisplayName}", ConsoleLineKind.Info);
        _view.SetStatus($"In esecuzione: {script.DisplayName}");
        _view.SetRunning(true);
        try
        {
            var result = await _runner.RunAsync(script, null, _lifetime.Token).ConfigureAwait(true);
            _view.AppendConsole(DescribeResult(script, result),
                result.Succeeded ? ConsoleLineKind.Info : ConsoleLineKind.Error);
        }
        finally
        {
            _view.SetRunning(_runner.RunningCount > 0);
            _view.SetStatus("Pronto");
        }
    }

    private static string DescribeResult(ScriptInfo script, ScriptRunResult result) =>
        result.WasCancelled
            ? $"■ {script.DisplayName} interrotto ({result.Duration.TotalSeconds:F1}s)"
            : result.ExitCode == 0
                ? $"✔ {script.DisplayName} completato ({result.Duration.TotalSeconds:F1}s)"
                : $"✖ {script.DisplayName} terminato con codice {result.ExitCode} ({result.Duration.TotalSeconds:F1}s)";

    private Task StopAllAsync() => _runner.StopAllAsync();

    private void OnScriptOutput(object? sender, ScriptOutputEventArgs e)
    {
        var text = _runner.RunningCount > 1 ? $"[{e.ScriptId}] {e.Text}" : e.Text;
        _view.AppendConsole(text, e.Stream == OutputStream.StandardError ? ConsoleLineKind.Error : ConsoleLineKind.Output);
    }

    // --------------------------------------------------------- catalogo

    private void OnCatalogChanged(object? sender, EventArgs e) =>
        _view.Post(() =>
        {
            if (_disposed) return;
            RefreshCatalogView();
            ShowShortcuts();
            UpdateUserFolderInfo();
            RunSafe(ProvisionAllAsync, "Analisi dipendenze");
        });

    private void RefreshCatalogView() => _view.SetScripts(_catalog.Scripts);

    // ------------------------------------------------------------ editor

    private void OpenInEditor(string scriptId)
    {
        if (!_catalog.TryGet(scriptId, out var script))
        {
            _view.ShowError($"Lo script '{scriptId}' non è presente nel catalogo.");
            return;
        }
        if (!File.Exists(script.EntryPoint))
        {
            _view.ShowError($"Il file dello script non esiste più: {script.EntryPoint}");
            return;
        }

        var editor = ResolveEditor();
        if (editor is null) return;

        try { _editor.Open(editor, script.EntryPoint); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            _logger.Error($"Avvio dell'editor '{editor}' fallito.", ex);
            _view.ShowError($"Impossibile avviare l'editor: {ex.Message}");
        }
    }

    private string? ResolveEditor()
    {
        var saved = _settings.Current.EditorPath;
        if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved)) return saved;

        var found = _editor.FindDefaultEditor();
        if (found is not null) return found;

        _view.ShowInfo("Notepad++ non è stato trovato. Seleziona il file notepad++.exe: la scelta verrà ricordata.");
        var picked = _view.ShowEditorDialog();
        if (picked is null) return null;
        if (!File.Exists(picked))
        {
            _view.ShowError("Il file selezionato non esiste.");
            return null;
        }

        try { _settings.Save(_settings.Current with { EditorPath = picked }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Salvataggio di settings.json fallito.", ex);
        }
        return picked;
    }

    // ----------------------------------------------------- Cartella Utente

    private void UpdateUserFolderInfo() => _view.SetUserFolderInfo(_catalog.UserFolder, _catalog.IsUserFolderAvailable);

    private void WarnIfUserFolderUnavailable()
    {
        if (_catalog.UserFolder is { } folder && !_catalog.IsUserFolderAvailable)
        {
            _view.AppendConsole(
                $"Cartella Utente non raggiungibile: {folder}. Gli script al suo interno non sono disponibili; " +
                "usa Script › Aggiorna catalogo quando torna accessibile.",
                ConsoleLineKind.Error);
        }
    }

    private void ChooseUserFolder()
    {
        var chosen = _view.ShowFolderDialog(_settings.Current.UserFolder);
        if (chosen is null) return;

        var error = UserFolderRules.Validate(_paths, chosen);
        if (error is not null) { _view.ShowError(error); return; }
        ApplyUserFolder(Path.GetFullPath(chosen));
    }

    private void ClearUserFolder()
    {
        if (_settings.Current.UserFolder is null) return;
        if (!_view.Confirm("Rimuovere la Cartella Utente? Gli script al suo interno non saranno più nel catalogo (i file non vengono toccati).")) return;
        ApplyUserFolder(null);
    }

    private void ApplyUserFolder(string? folder)
    {
        try { _settings.Save(_settings.Current with { UserFolder = folder }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Salvataggio di settings.json fallito.", ex);
            _view.ShowError($"Impossibile salvare le impostazioni: {ex.Message}");
            return;
        }

        _catalog.SetUserFolder(folder);
        UpdateUserFolderInfo();
    }

    // ---------------------------------------------------- avvio veloce

    private void OnShortcutsChanged(object? sender, EventArgs e) =>
        _view.Post(() => { if (!_disposed) ShowShortcuts(); });

    private void ShowShortcuts()
    {
        var items = _shortcuts.Shortcuts
            .Select(s => new QuickLaunchItem(
                s,
                string.IsNullOrWhiteSpace(s.IconPath) ? null : _paths.ResolvePath(s.IconPath),
                _catalog.TryGet(s.ScriptId, out _)))
            .ToList();
        _view.SetShortcuts(items);
    }

    private void AddShortcut()
    {
        var scripts = _catalog.Scripts;
        if (scripts.Count == 0)
        {
            _view.ShowInfo("Il catalogo è vuoto: aggiungi una cartella con uno script in 'scripts'.");
            return;
        }
        var draft = _view.ShowShortcutDialog(scripts, null);
        if (draft is null) return;
        SaveShortcut(existing: null, draft);
    }

    private void EditShortcut(string id)
    {
        var existing = _shortcuts.Shortcuts.FirstOrDefault(s => s.Id == id);
        if (existing is null) return;

        var initial = new ShortcutDraft(
            existing.Name,
            existing.ScriptId,
            string.IsNullOrWhiteSpace(existing.IconPath) ? null : _paths.ResolvePath(existing.IconPath));
        var draft = _view.ShowShortcutDialog(_catalog.Scripts, initial);
        if (draft is null) return;
        SaveShortcut(existing, draft);
    }

    private void SaveShortcut(Shortcut? existing, ShortcutDraft draft)
    {
        var error = draft.Validate();
        if (error is not null) { _view.ShowError(error); return; }

        try
        {
            var icon = ResolveIconForSave(existing, draft.IconPath);
            var final = draft with { IconPath = icon };
            if (existing is null) _shortcuts.Add(final);
            else _shortcuts.Update(existing.Id, final);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            _logger.Error("Salvataggio del pulsante fallito.", ex);
            _view.ShowError($"Impossibile salvare il pulsante: {ex.Message}");
        }
    }

    private string? ResolveIconForSave(Shortcut? existing, string? chosenIconPath)
    {
        if (string.IsNullOrWhiteSpace(chosenIconPath)) return null;
        if (existing?.IconPath is { Length: > 0 } stored &&
            string.Equals(_paths.ResolvePath(stored), Path.GetFullPath(chosenIconPath), StringComparison.OrdinalIgnoreCase))
        {
            return stored;
        }
        return _shortcuts.ImportIcon(chosenIconPath);
    }

    private void RemoveShortcut(string id)
    {
        var existing = _shortcuts.Shortcuts.FirstOrDefault(s => s.Id == id);
        if (existing is null) return;
        if (_view.Confirm($"Rimuovere il pulsante '{existing.Name}'?")) _shortcuts.Remove(id);
    }

    // ------------------------------------------------------ drag & drop

    private void HandleScriptsDropped(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;

        if (paths.Count == 1 && Directory.Exists(paths[0]))
        {
            var candidate = paths[0];
            var error = UserFolderRules.Validate(_paths, candidate);
            if (error is not null)
            {
                _logger.Info($"Drop di '{candidate}' non valido come Cartella Utente ({error}); provo l'import come script.");
                ImportScriptsFromPaths(paths);
                return;
            }

            if (_view.Confirm($"Impostare\n\n{candidate}\n\ncome Cartella Utente?"))
            {
                ApplyUserFolder(Path.GetFullPath(candidate));
            }
            return;
        }

        ImportScriptsFromPaths(paths);
    }

    private void ImportScriptsFromPaths(IReadOnlyList<string> paths)
    {
        var imported = new List<string>();
        var skipped = new List<string>();
        var errors = new List<string>();

        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || name.StartsWith('_'))
                    {
                        skipped.Add($"{path} (nome non valido)");
                        continue;
                    }
                    var destination = Path.Combine(_paths.ScriptsDirectory, name);
                    if (Directory.Exists(destination))
                    {
                        if (!_view.Confirm($"Esiste già lo script '{name}'. Sovrascrivere?"))
                        {
                            skipped.Add(path);
                            continue;
                        }
                        Directory.Delete(destination, recursive: true);
                    }
                    CopyDirectory(path, destination);
                    imported.Add(name);
                }
                else if (File.Exists(path) &&
                         string.Equals(Path.GetExtension(path), ".py", StringComparison.OrdinalIgnoreCase))
                {
                    var stem = Path.GetFileNameWithoutExtension(path);
                    if (string.IsNullOrWhiteSpace(stem) || stem.StartsWith('.') || stem.StartsWith('_'))
                    {
                        skipped.Add($"{path} (nome non valido)");
                        continue;
                    }
                    var destination = Path.Combine(_paths.ScriptsDirectory, stem);
                    if (Directory.Exists(destination))
                    {
                        if (!_view.Confirm($"Esiste già lo script '{stem}'. Sovrascrivere?"))
                        {
                            skipped.Add(path);
                            continue;
                        }
                        Directory.Delete(destination, recursive: true);
                    }
                    Directory.CreateDirectory(destination);
                    File.Copy(path, Path.Combine(destination, stem + ".py"));
                    imported.Add(stem);
                }
                else
                {
                    skipped.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.Error($"Import di '{path}' fallito.", ex);
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        if (imported.Count > 0)
        {
            _view.AppendConsole($"Importati {imported.Count} script: {string.Join(", ", imported)}", ConsoleLineKind.Info);
            _catalog.Refresh();
        }
        if (skipped.Count > 0)
            _view.AppendConsole($"Ignorati: {string.Join(", ", skipped)}", ConsoleLineKind.Info);
        if (errors.Count > 0)
            _view.ShowError("Alcuni script non sono stati importati:\n\n" + string.Join("\n", errors));
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    // ------------------------------------------------------ chiusura

    private void OnClosingRequested(object? sender, CancelEventArgs e)
    {
        if (_shutdownCompleted) return;
        e.Cancel = true;
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        RunSafe(ShutdownAsync, "Chiusura");
    }

    private async Task ShutdownAsync()
    {
        try
        {
            if (_runner.RunningCount > 0 &&
                !_view.Confirm("Ci sono script in esecuzione: verranno terminati. Chiudere comunque?"))
            {
                _shutdownStarted = false;
                return;
            }

            await _lifetime.CancelAsync().ConfigureAwait(true);
            await _runner.StopAllAsync().ConfigureAwait(true);
            _shutdownCompleted = true;
        }
        catch (Exception ex)
        {
            _logger.Error("Errore durante l'arresto ordinato.", ex);
            _shutdownCompleted = true;
        }
        _view.CloseView();
    }

    // ------------------------------------------------------- utilità

    private async void RunSafe(Func<Task> action, string context)
    {
        try { await action().ConfigureAwait(true); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.Error($"{context}: errore non gestito.", ex);
            _view.AppendConsole($"{context}: {ex.Message}", ConsoleLineKind.Error);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _runner.OutputReceived -= OnScriptOutput;
        _catalog.CatalogChanged -= OnCatalogChanged;
        _shortcuts.Changed -= OnShortcutsChanged;
        _lifetime.Dispose();
        _provisionGate.Dispose();
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}