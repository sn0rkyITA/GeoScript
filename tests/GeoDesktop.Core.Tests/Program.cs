using System.ComponentModel;
using System.Diagnostics;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Environment;
using GeoDesktop.Core.Execution;
using GeoDesktop.Core.Infrastructure;
using GeoDesktop.Core.Presentation;

// Harness di test minimale (nessuna dipendenza NuGet): eseguibile con `dotnet run`.
// I test di integrazione usano un vero interprete Python ("python3" o variabile GEODESKTOP_TEST_PYTHON).

var failures = 0;
var executed = 0;

async Task Test(string name, Func<Task> body)
{
    executed++;
    try
    {
        await body();
        Console.WriteLine($"  OK    {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"  FAIL  {name}\n        {ex.GetType().Name}: {ex.Message}");
    }
}

void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

void Equal<T>(T expected, T actual, string what) =>
    Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: atteso '{expected}', ottenuto '{actual}'");

void SequenceEqual(IEnumerable<string> expected, IEnumerable<string> actual, string what) =>
    Check(expected.SequenceEqual(actual), $"{what}: atteso [{string.Join(", ", expected)}], ottenuto [{string.Join(", ", actual)}]");

string NewTempDir()
{
    var path = Path.Combine(Path.GetTempPath(), "geodesktop-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    return path;
}

var pythonExe = System.Environment.GetEnvironmentVariable("GEODESKTOP_TEST_PYTHON") ?? "python3";
var pythonAvailable = false;
try
{
    var probe = await new ProcessExecutor().RunAsync(new ProcessSpec(pythonExe, ["--version"]), CancellationToken.None);
    pythonAvailable = probe.Succeeded;
}
catch (Win32Exception) { }
Console.WriteLine($"Python per i test di integrazione: {(pythonAvailable ? pythonExe : "NON DISPONIBILE (test saltati)")}");

Console.WriteLine("\nPthFilePatcher");
await Test("decommenta import site e aggiunge Lib\\site-packages", () =>
{
    var patched = PthFilePatcher.Patch(["python312.zip", ".", "", "# Uncomment to run site.main() automatically", "#import site"]);
    Check(patched.Contains("import site"), "import site mancante");
    Check(!patched.Contains("#import site"), "import site ancora commentato");
    Check(patched.Contains(@"Lib\site-packages"), "site-packages mancante");
    Check(patched.ToList().IndexOf(@"Lib\site-packages") < patched.ToList().IndexOf("import site"), "ordine errato");
    return Task.CompletedTask;
});
await Test("è idempotente", () =>
{
    var once = PthFilePatcher.Patch(["python312.zip", ".", "#import site"]);
    var twice = PthFilePatcher.Patch(once);
    SequenceEqual(once, twice, "doppia applicazione");
    Check(PthFilePatcher.IsSiteEnabled(twice), "IsSiteEnabled false");
    return Task.CompletedTask;
});
await Test("aggiunge import site se la riga manca del tutto", () =>
{
    var patched = PthFilePatcher.Patch(["python312.zip", "."]);
    Check(PthFilePatcher.IsSiteEnabled(patched), "import site non aggiunto");
    return Task.CompletedTask;
});

Console.WriteLine("\nPackageNames / PackageNameMapper");
await Test("normalizzazione PEP 503", () =>
{
    Equal("opencv-python", PackageNames.Normalize("opencv_python"), "underscore");
    Equal("pillow", PackageNames.Normalize("Pillow>=10.0"), "specificatore");
    Equal("zope-interface", PackageNames.Normalize("zope.interface"), "punto");
    return Task.CompletedTask;
});
await Test("mappa alias noti, lascia invariati gli altri, accetta override", () =>
{
    var mapper = new PackageNameMapper(new Dictionary<string, string> { ["miolib"] = "mia-libreria" });
    Equal("opencv-python", mapper.Map("cv2"), "cv2");
    Equal("Pillow", mapper.Map("PIL"), "PIL");
    Equal("numpy", mapper.Map("numpy"), "numpy");
    Equal("mia-libreria", mapper.Map("miolib"), "override");
    return Task.CompletedTask;
});

Console.WriteLine("\nCatalogo script");
await Test("individua entry-point, ignora cartelle ambigue/vuote/nascoste", () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    void Py(string folder, string file) { Directory.CreateDirectory(Path.Combine(paths.ScriptsDirectory, folder)); File.WriteAllText(Path.Combine(paths.ScriptsDirectory, folder, file), "print(1)"); }
    Py("Analisi_Geo", "Analisi_Geo.py");
    Py("Con_Main", "main.py");
    Py("Ambigua", "a.py"); Py("Ambigua", "b.py");
    Py("Unico", "qualunque.py");
    Directory.CreateDirectory(Path.Combine(paths.ScriptsDirectory, "Vuota"));
    Py("_privata", "x.py");
    File.WriteAllText(Path.Combine(paths.ScriptsDirectory, "Analisi_Geo", "icona.png"), "x");

    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    catalog.Start();
    SequenceEqual(["Analisi_Geo", "Con_Main", "Unico"], catalog.Scripts.Select(s => s.Id), "id catalogo");
    Equal("Analisi Geo", catalog.Scripts[0].DisplayName, "nome visualizzato");
    Check(catalog.Scripts[0].IconPath is not null, "icona non rilevata");
    Check(catalog.TryGet("con_main", out _), "TryGet case-insensitive");
    return Task.CompletedTask;
});
await Test("il watcher rileva una nuova cartella script", async () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    var changed = new TaskCompletionSource();
    catalog.Start();
    catalog.CatalogChanged += (_, _) => { if (catalog.Scripts.Count == 1) changed.TrySetResult(); };
    var folder = Path.Combine(paths.ScriptsDirectory, "Nuovo");
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "Nuovo.py"), "print(1)");
    var done = await Task.WhenAny(changed.Task, Task.Delay(8000));
    Check(done == changed.Task, "nessuna notifica entro 8s");
});

Console.WriteLine("\nShortcut");
await Test("validazione bozza", () =>
{
    Check(new ShortcutDraft("", "x", null).Validate() is not null, "nome vuoto accettato");
    Check(new ShortcutDraft("ok", null, null).Validate() is not null, "script mancante accettato");
    Check(new ShortcutDraft(new string('a', 41), "x", null).Validate() is not null, "nome lungo accettato");
    Check(new ShortcutDraft("ok", "x", null).Validate() is null, "bozza valida rifiutata");
    return Task.CompletedTask;
});
await Test("CRUD, persistenza e icone", () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    var manager = new ShortcutManager(paths, NullLogger.Instance);
    manager.Load();
    var source = Path.Combine(root, "mia.png");
    File.WriteAllText(source, "png");
    var icon = manager.ImportIcon(source);
    Check(!Path.IsPathRooted(icon), "icona non relativa");
    Check(File.Exists(paths.ResolvePath(icon)), "icona non copiata");

    var added = manager.Add(new ShortcutDraft(" Rapido ", "Analisi_Geo", icon));
    Equal("Rapido", added.Name, "trim del nome");

    var reloaded = new ShortcutManager(paths, NullLogger.Instance);
    reloaded.Load();
    Equal(1, reloaded.Shortcuts.Count, "persistenza");
    Equal("Analisi_Geo", reloaded.Shortcuts[0].ScriptId, "script persistito");

    reloaded.Update(added.Id, new ShortcutDraft("Nuovo nome", "Analisi_Geo", null));
    Check(!File.Exists(paths.ResolvePath(icon)), "icona orfana non eliminata");
    Check(reloaded.Remove(added.Id), "rimozione fallita");
    Equal(0, reloaded.Shortcuts.Count, "lista non vuota dopo rimozione");
    Check(!reloaded.Remove("inesistente"), "rimozione di id inesistente");
    return Task.CompletedTask;
});
await Test("file JSON corrotto: si riparte da vuoto e si conserva una copia", () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    File.WriteAllText(paths.ShortcutsFile, "{ non è json");
    var manager = new ShortcutManager(paths, NullLogger.Instance);
    manager.Load();
    Equal(0, manager.Shortcuts.Count, "lista");
    Check(Directory.GetFiles(root, "user_shortcuts.json.bad-*").Length == 1, "copia .bad assente");
    return Task.CompletedTask;
});
await Test("ImportIcon rifiuta formati non supportati", () =>
{
    var manager = new ShortcutManager(new AppPaths(NewTempDir()), NullLogger.Instance);
    try { manager.ImportIcon("x.exe"); }
    catch (ArgumentException) { return Task.CompletedTask; }
    throw new InvalidOperationException("estensione .exe accettata");
});

Console.WriteLine("\nPipPackageManager (processo simulato)");
await Test("GetMissing confronta nomi normalizzati", async () =>
{
    var env = new FakeEnvironment(pythonExe, NewTempDir());
    var executor = new FakeExecutor(spec => new ProcessResult(0, "[\"Pillow\",\"opencv_python\"]", ""));
    var manager = new PipPackageManager(env, executor, NullLogger.Instance);
    var missing = await manager.GetMissingAsync(["pillow", "opencv-python", "scipy"], CancellationToken.None);
    SequenceEqual(["scipy"], missing, "mancanti");
});
await Test("Install: un fallimento non blocca gli altri; opzioni rifiutate", async () =>
{
    var env = new FakeEnvironment(pythonExe, NewTempDir());
    var executor = new FakeExecutor(spec => spec.Arguments.Contains("rottopkg")
        ? new ProcessResult(1, "", "ERROR: No matching distribution found for rottopkg\n")
        : new ProcessResult(0, "", ""));
    var manager = new PipPackageManager(env, executor, NullLogger.Instance);
    var results = await manager.InstallAsync(["rottopkg", "numpy", "--index-url=evil"], null, CancellationToken.None);
    Equal(3, results.Count, "risultati");
    Check(!results[0].Succeeded && results[0].Error!.Contains("No matching"), "errore pip non riportato");
    Check(results[1].Succeeded, "numpy non installato");
    Check(!results[2].Succeeded, "opzione pip non rifiutata");
    Check(executor.Calls.Count == 2, "pip invocato per la stringa-opzione");
});

Console.WriteLine("\nDependencyAnalyzerService (AST con Python reale)");
if (pythonAvailable)
{
    await Test("estrae import esterni, filtra stdlib e moduli locali, mappa gli alias", async () =>
    {
        var root = NewTempDir();
        var scriptDir = Path.Combine(root, "scripts", "Demo");
        Directory.CreateDirectory(Path.Combine(scriptDir, "pkg"));
        File.WriteAllText(Path.Combine(scriptDir, "Demo.py"), """
            #!/usr/bin/env python
            # -*- coding: utf-8 -*-
            import os, sys
            import numpy as np
            import cv2
            from PIL import Image
            from helper import util
            from pkg.sub import thing
            from . import relativo
            try:
                import laspy
            except ImportError:
                pass
            def f():
                import requests.adapters
            """);
        File.WriteAllText(Path.Combine(scriptDir, "helper.py"), "import shapely\n");
        File.WriteAllText(Path.Combine(scriptDir, "pkg", "sub.py"), "import pyproj\n");
        File.WriteAllText(Path.Combine(scriptDir, "rotto.py"), "def (:\n");

        var env = new FakeEnvironment(pythonExe, Path.Combine(root, "support"));
        var analyzer = new DependencyAnalyzerService(env, new ProcessExecutor(), new PackageNameMapper(), NullLogger.Instance);
        var script = new ScriptInfo("Demo", "Demo", scriptDir, Path.Combine(scriptDir, "Demo.py"), null);
        var report = await analyzer.AnalyzeAsync(script, CancellationToken.None);

        SequenceEqual(["laspy", "numpy", "opencv-python", "Pillow", "pyproj", "requests", "shapely"],
            report.RequiredPackages, "pacchetti richiesti");
        Check(report.ExternalImports.Contains("cv2") && !report.ExternalImports.Contains("os"), "import esterni errati");
    });
}

Console.WriteLine("\nScriptRunner (Python reale)");
if (pythonAvailable)
{
    await Test("esegue con WorkingDirectory, import locali, stdout/stderr e codice di uscita", async () =>
    {
        var root = NewTempDir();
        var dir = Path.Combine(root, "S");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "dati.txt"), "contenuto-relativo");
        File.WriteAllText(Path.Combine(dir, "modulo_locale.py"), "VALORE = 'da-modulo-locale'\n");
        File.WriteAllText(Path.Combine(dir, "S.py"), """
            import sys, modulo_locale
            print(open("dati.txt", encoding="utf-8").read())
            print(modulo_locale.VALORE)
            print("àèì ✓")
            print("errore-simulato", file=sys.stderr)
            sys.exit(3)
            """);
        var env = new FakeEnvironment(pythonExe, Path.Combine(root, "support"));
        var runner = new ScriptRunner(env, NullLogger.Instance);
        var lines = new List<(OutputStream, string)>();
        runner.OutputReceived += (_, e) => { lock (lines) lines.Add((e.Stream, e.Text)); };

        var result = await runner.RunAsync(new ScriptInfo("S", "S", dir, Path.Combine(dir, "S.py"), null), null, CancellationToken.None);
        Equal(3, result.ExitCode, "codice di uscita");
        Check(!result.Succeeded, "Succeeded true con codice 3");
        lock (lines)
        {
            Check(lines.Contains((OutputStream.StandardOutput, "contenuto-relativo")), "WorkingDirectory non rispettata");
            Check(lines.Contains((OutputStream.StandardOutput, "da-modulo-locale")), "import locale fallito");
            Check(lines.Contains((OutputStream.StandardOutput, "àèì ✓")), "UTF-8 alterato");
            Check(lines.Contains((OutputStream.StandardError, "errore-simulato")), "stderr non catturato");
        }
        Equal(0, runner.RunningCount, "processi residui");
    });
    await Test("l'annullamento termina il processo rapidamente", async () =>
    {
        var root = NewTempDir();
        var dir = Path.Combine(root, "Lento");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Lento.py"), "import time\nprint('inizio', flush=True)\ntime.sleep(60)\n");
        var env = new FakeEnvironment(pythonExe, Path.Combine(root, "support"));
        var runner = new ScriptRunner(env, NullLogger.Instance);
        var started = new TaskCompletionSource();
        runner.OutputReceived += (_, _) => started.TrySetResult();

        var watch = Stopwatch.StartNew();
        var run = runner.RunAsync(new ScriptInfo("Lento", "Lento", dir, Path.Combine(dir, "Lento.py"), null), null, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAllAsync();
        var result = await run;
        Check(result.WasCancelled, "WasCancelled false");
        Check(watch.Elapsed < TimeSpan.FromSeconds(15), $"arresto troppo lento: {watch.Elapsed.TotalSeconds:F1}s");
    });
}

Console.WriteLine("\nPythonEnvironmentManager (download e pip simulati)");
await Test("bootstrap: estrae, abilita import site, installa pip, rinomina atomicamente", async () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    var executor = new FakeExecutor(spec =>
    {
        if (spec.Arguments[0].EndsWith("get-pip.py"))
        {
            Directory.CreateDirectory(Path.Combine(spec.WorkingDirectory!, "Lib", "site-packages", "pip"));
            File.WriteAllText(Path.Combine(spec.WorkingDirectory!, "Lib", "site-packages", "pip", "__init__.py"), "");
        }
        return new ProcessResult(0, "", "");
    });
    var manager = new PythonEnvironmentManager(paths, new FakeDownloader(), executor, NullLogger.Instance);
    Check(!manager.IsRuntimeReady(), "runtime pronto prima del bootstrap");

    var reports = new List<BootstrapProgress>();
    await manager.EnsureRuntimeAsync(new Progress<BootstrapProgress>(reports.Add), CancellationToken.None);

    Check(manager.IsRuntimeReady(), "runtime non pronto dopo il bootstrap");
    Check(!Directory.Exists(paths.RuntimeStagingDirectory), "cartella di staging residua");
    Check(!Directory.Exists(paths.TempDirectory) || Directory.GetFiles(paths.TempDirectory).Length == 0, "file temporanei residui");
    var pth = File.ReadAllLines(Path.Combine(paths.RuntimeDirectory, "python312._pth"));
    Check(pth.Contains("import site") && pth.Contains(@"Lib\site-packages"), "._pth non configurato");
    Check(File.Exists(manager.SupportScripts.AstImportsPath), "script di servizio non scritti");

    var callsBefore = executor.Calls.Count;
    await manager.EnsureRuntimeAsync(null, CancellationToken.None);
    Equal(callsBefore, executor.Calls.Count, "il secondo Ensure non deve rifare il bootstrap");
});
await Test("bootstrap fallito (pip): nessun runtime parziale e nessun residuo", async () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    var executor = new FakeExecutor(spec => new ProcessResult(1, "", "boom"));
    var manager = new PythonEnvironmentManager(paths, new FakeDownloader(), executor, NullLogger.Instance);
    try { await manager.EnsureRuntimeAsync(null, CancellationToken.None); }
    catch (RuntimeBootstrapException) { }
    Check(!manager.IsRuntimeReady(), "runtime dichiarato pronto");
    Check(!Directory.Exists(paths.RuntimeDirectory), "runtime parziale presente");
    Check(!Directory.Exists(paths.RuntimeStagingDirectory), "staging residuo");
});
await Test("bootstrap offline (download fallito): errore chiaro e nessun residuo", async () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    var manager = new PythonEnvironmentManager(paths, new FakeDownloader { Fail = true }, new FakeExecutor(_ => new ProcessResult(0, "", "")), NullLogger.Instance);
    try { await manager.EnsureRuntimeAsync(null, CancellationToken.None); throw new InvalidOperationException("nessuna eccezione"); }
    catch (RuntimeBootstrapException) { }
    Check(!Directory.Exists(paths.RuntimeDirectory) && !Directory.Exists(paths.RuntimeStagingDirectory), "residui su disco");
});

Console.WriteLine("\nMainPresenter (view simulata)");
await Test("l'avvio è bloccato se le dipendenze non sono installabili (offline)", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.Provisioner.Result = s => new ProvisioningResult(s.Id, ["numpy"], [], [new PackageInstallResult("numpy", false, "offline")]);
    await h.Presenter.RunScriptAsync("Demo");
    Equal(0, h.Runner.Runs, "il runner è stato invocato");
    Check(h.View.Console.Any(l => l.Contains("dipendenze mancanti") && l.Contains("numpy")), "messaggio mancante");
});
await Test("esecuzione riuscita: log info e stato running ripristinato", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    await h.Presenter.RunScriptAsync("Demo");
    Equal(1, h.Runner.Runs, "esecuzioni");
    Check(h.View.Console.Any(l => l.Contains("completato")), "nessun messaggio di completamento");
    Check(h.View.RunningStates.SequenceEqual([true, false]), "stati running: " + string.Join(",", h.View.RunningStates));
});
await Test("script inesistente: errore mostrato, nessuna esecuzione", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    await h.Presenter.RunScriptAsync("NonEsiste");
    Equal(0, h.Runner.Runs, "esecuzioni");
    Check(h.View.Errors.Count == 1, "errore non mostrato");
});
await Test("chiusura: arresta i processi e chiude solo a fine arresto", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.Runner.RunningCountValue = 1;
    h.View.ConfirmAnswer = true;
    var args = new CancelEventArgs();
    h.View.RaiseClosing(args);
    Check(args.Cancel, "la chiusura non è stata rimandata");
    await h.View.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Equal(1, h.Runner.StopAllCalls, "StopAll");
    var second = new CancelEventArgs();
    h.View.RaiseClosing(second);
    Check(!second.Cancel, "la seconda richiesta di chiusura va accettata");
});
await Test("chiusura rifiutata dall'utente: nessun arresto", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.Runner.RunningCountValue = 1;
    h.View.ConfirmAnswer = false;
    var args = new CancelEventArgs();
    h.View.RaiseClosing(args);
    await Task.Delay(200);
    Check(args.Cancel, "chiusura non annullata");
    Equal(0, h.Runner.StopAllCalls, "StopAll");
    Check(!h.View.Closed.Task.IsCompleted, "vista chiusa nonostante il rifiuto");
});
await Test("aggiunta pulsante: bozza invalida non viene salvata", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.View.DialogResult = new ShortcutDraft("", "Demo", null);
    h.View.RaiseAddShortcut();
    await Task.Delay(100);
    Equal(0, h.Shortcuts.Shortcuts.Count, "shortcut salvati");
    Check(h.View.Errors.Count == 1, "errore non mostrato");
    h.View.DialogResult = new ShortcutDraft("Valido", "Demo", null);
    h.View.RaiseAddShortcut();
    await Task.Delay(100);
    Equal(1, h.Shortcuts.Shortcuts.Count, "shortcut valido non salvato");
});

Console.WriteLine("\nCartella Utente: catalogo a due radici");
void PyFolder(string baseDir, string folder, string file)
{
    Directory.CreateDirectory(Path.Combine(baseDir, folder));
    File.WriteAllText(Path.Combine(baseDir, folder, file), "print(1)");
}
await Test("Id con prefisso per la Cartella Utente: nomi omonimi non collidono", () =>
{
    var paths = new AppPaths(NewTempDir());
    var user = NewTempDir();
    PyFolder(paths.ScriptsDirectory, "Dup", "Dup.py");
    PyFolder(paths.ScriptsDirectory, "Solo_Cat", "Solo_Cat.py");
    PyFolder(user, "Dup", "Dup.py");
    PyFolder(user, "Solo_Utente", "Solo_Utente.py");

    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    catalog.SetUserFolder(user);
    catalog.Start();
    SequenceEqual(["Dup", "Solo_Cat", "ext:Dup", "ext:Solo_Utente"], catalog.Scripts.Select(x => x.Id), "id");
    SequenceEqual(["Catalog", "Catalog", "UserFolder", "UserFolder"], catalog.Scripts.Select(x => x.Origin.ToString()), "origini");
    Check(catalog.TryGet("ext:dup", out var found) && found.Directory.StartsWith(user), "TryGet ext:Dup");
    Check(catalog.IsUserFolderAvailable, "cartella dichiarata non disponibile");
    return Task.CompletedTask;
});
await Test("Cartella Utente mancante: nessun errore, solo catalogo; torna disponibile con Refresh", () =>
{
    var paths = new AppPaths(NewTempDir());
    PyFolder(paths.ScriptsDirectory, "Uno", "Uno.py");
    var missing = Path.Combine(NewTempDir(), "non-esiste");

    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    catalog.SetUserFolder(missing);
    catalog.Start();
    Equal(1, catalog.Scripts.Count, "script con cartella mancante");
    Check(!catalog.IsUserFolderAvailable, "cartella mancante dichiarata disponibile");
    Equal(missing, catalog.UserFolder, "impostazione conservata");

    PyFolder(missing, "Due", "Due.py");
    catalog.Refresh();
    Check(catalog.TryGet("ext:Due", out _), "script non comparso dopo il ritorno della cartella");
    Check(catalog.IsUserFolderAvailable, "cartella tornata ma non disponibile");
    return Task.CompletedTask;
});
await Test("SetUserFolder(null) rimuove gli script utente e notifica il cambiamento", () =>
{
    var paths = new AppPaths(NewTempDir());
    var user = NewTempDir();
    PyFolder(user, "X", "X.py");
    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    catalog.Start();
    var notifications = 0;
    catalog.CatalogChanged += (_, _) => notifications++;

    catalog.SetUserFolder(user);
    Check(catalog.TryGet("ext:X", out _), "script utente assente dopo SetUserFolder");
    catalog.SetUserFolder(null);
    Check(!catalog.TryGet("ext:X", out _), "script utente ancora presente dopo la rimozione");
    Check(catalog.UserFolder is null, "UserFolder non azzerata");
    Check(notifications >= 2, "CatalogChanged non sollevato");
    return Task.CompletedTask;
});
await Test("il watcher rileva i nuovi script nella Cartella Utente", async () =>
{
    var paths = new AppPaths(NewTempDir());
    var user = NewTempDir();
    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    var seen = new TaskCompletionSource();
    catalog.SetUserFolder(user);
    catalog.Start();
    catalog.CatalogChanged += (_, _) => { if (catalog.TryGet("ext:Nuovo", out _)) seen.TrySetResult(); };
    PyFolder(user, "Nuovo", "Nuovo.py");
    var done = await Task.WhenAny(seen.Task, Task.Delay(8000));
    Check(done == seen.Task, "nessuna notifica entro 8s");
});

Console.WriteLine("\nCartella Utente: sezione Utility (script singoli)");
await Test("Utility: ogni .py è uno script; _file, sottocartelle e non-.py esclusi; la cartella non è uno script normale", () =>
{
    var paths = new AppPaths(NewTempDir());
    var user = NewTempDir();
    var util = Path.Combine(user, "Utility");
    Directory.CreateDirectory(Path.Combine(util, "sotto"));
    File.WriteAllText(Path.Combine(util, "conta_punti.py"), "print(1)");
    File.WriteAllText(Path.Combine(util, "conta_punti.png"), "x");
    File.WriteAllText(Path.Combine(util, "a.py"), "print(1)");
    File.WriteAllText(Path.Combine(util, "_utils.py"), "X = 1");
    File.WriteAllText(Path.Combine(util, "note.txt"), "x");
    File.WriteAllText(Path.Combine(util, "sotto", "x.py"), "print(1)");
    PyFolder(user, "Normale", "Normale.py");

    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    catalog.SetUserFolder(user);
    catalog.Start();
    SequenceEqual(["ext:Normale", "ext:Utility/a", "ext:Utility/conta_punti"], catalog.Scripts.Select(x => x.Id), "id");
    Check(!catalog.TryGet("ext:Utility", out _), "la cartella Utility è stata trattata come script");

    Check(catalog.TryGet("ext:Utility/conta_punti", out var s1), "script Utility non trovato");
    Equal("conta punti", s1.DisplayName, "nome visualizzato");
    Equal("Utility", s1.Section, "sezione");
    Check(s1.IsSingleFile, "IsSingleFile falso");
    Equal(util, s1.Directory, "cartella di lavoro");
    Check(s1.EntryPoint.EndsWith("conta_punti.py"), "entry-point");
    Check(s1.IconPath is not null && s1.IconPath.EndsWith("conta_punti.png"), "icona non associata");
    Check(catalog.TryGet("ext:Normale", out var n) && n.Section is null && !n.IsSingleFile, "script normale con sezione");
    return Task.CompletedTask;
});
await Test("Utility: assente o vuota non crea problemi e il watcher la rileva", async () =>
{
    var paths = new AppPaths(NewTempDir());
    var user = NewTempDir();
    using var catalog = new ScriptCatalogService(paths, NullLogger.Instance);
    catalog.SetUserFolder(user);
    catalog.Start();
    Equal(0, catalog.Scripts.Count, "script con Utility assente");

    var seen = new TaskCompletionSource();
    catalog.CatalogChanged += (_, _) => { if (catalog.TryGet("ext:Utility/nuova", out _)) seen.TrySetResult(); };
    Directory.CreateDirectory(Path.Combine(user, "Utility"));
    File.WriteAllText(Path.Combine(user, "Utility", "nuova.py"), "print(1)");
    var done = await Task.WhenAny(seen.Task, Task.Delay(8000));
    Check(done == seen.Task, "nessuna notifica entro 8s");
});
if (pythonAvailable)
{
    await Test("Utility: l'analisi usa solo l'entry-point e i moduli _*.py; i file affiancati sono locali", async () =>
    {
        var root = NewTempDir();
        var util = Path.Combine(root, "Utility");
        Directory.CreateDirectory(util);
        File.WriteAllText(Path.Combine(util, "A.py"), "import requests\nimport b\nimport _helper\nimport nuovo_mod\n");
        File.WriteAllText(Path.Combine(util, "b.py"), "import shapely\n");
        File.WriteAllText(Path.Combine(util, "_helper.py"), "import numpy\n");
        File.WriteAllText(Path.Combine(util, "c.py"), "import pandas\n");

        var env = new FakeEnvironment(pythonExe, Path.Combine(root, "support"));
        var analyzer = new DependencyAnalyzerService(env, new ProcessExecutor(), new PackageNameMapper(), NullLogger.Instance);
        var script = new ScriptInfo("ext:Utility/A", "A", util, Path.Combine(util, "A.py"), null, ScriptOrigin.UserFolder, "Utility");

        var first = await analyzer.AnalyzeAsync(script, CancellationToken.None);
        SequenceEqual(["numpy", "nuovo_mod", "requests"], first.RequiredPackages, "pacchetti (prima)");
        Check(!first.RequiredPackages.Contains("shapely") && !first.RequiredPackages.Contains("pandas"), "pacchetti di script affiancati inclusi");

        // Un file affiancato che prima non esisteva diventa un modulo locale: la cache non deve restare stantia.
        File.WriteAllText(Path.Combine(util, "nuovo_mod.py"), "X = 1\n");
        var second = await analyzer.AnalyzeAsync(script, CancellationToken.None);
        SequenceEqual(["numpy", "requests"], second.RequiredPackages, "pacchetti (dopo il nuovo file)");
    });
    await Test("Utility: esecuzione con cartella Utility come cartella di lavoro e import di moduli _*.py", async () =>
    {
        var root = NewTempDir();
        var util = Path.Combine(root, "Utility");
        Directory.CreateDirectory(util);
        File.WriteAllText(Path.Combine(util, "_utils.py"), "def saluto():\n    return 'ciao-da-utils'\n");
        File.WriteAllText(Path.Combine(util, "dato.txt"), "dato-relativo");
        File.WriteAllText(Path.Combine(util, "mini.py"), "import _utils\nprint(_utils.saluto())\nprint(open('dato.txt').read())\n");

        var env = new FakeEnvironment(pythonExe, Path.Combine(root, "support"));
        var runner = new ScriptRunner(env, NullLogger.Instance);
        var lines = new List<string>();
        runner.OutputReceived += (_, e) => { lock (lines) lines.Add(e.Text); };
        var script = new ScriptInfo("ext:Utility/mini", "mini", util, Path.Combine(util, "mini.py"), null, ScriptOrigin.UserFolder, "Utility");

        var result = await runner.RunAsync(script, null, CancellationToken.None);
        Equal(0, result.ExitCode, "codice di uscita");
        lock (lines) Check(lines.Contains("ciao-da-utils") && lines.Contains("dato-relativo"), "output: " + string.Join("|", lines));
    });
}

Console.WriteLine("\nUserFolderRules e SettingsStore");
await Test("regole di validità della Cartella Utente", () =>
{
    var root = NewTempDir();
    var paths = new AppPaths(root);
    Directory.CreateDirectory(paths.ScriptsDirectory);
    var inside = Path.Combine(paths.ScriptsDirectory, "sub");
    Directory.CreateDirectory(inside);

    Check(UserFolderRules.Validate(paths, null) is not null, "null accettato");
    Check(UserFolderRules.Validate(paths, "  ") is not null, "vuoto accettato");
    Check(UserFolderRules.Validate(paths, Path.Combine(root, "inesistente")) is not null, "cartella inesistente accettata");
    Check(UserFolderRules.Validate(paths, paths.ScriptsDirectory) is not null, "coincidente con scripts accettata");
    Check(UserFolderRules.Validate(paths, paths.ScriptsDirectory + Path.DirectorySeparatorChar) is not null, "coincidente (con separatore) accettata");
    Check(UserFolderRules.Validate(paths, inside) is not null, "dentro scripts accettata");
    Check(UserFolderRules.Validate(paths, root) is not null, "cartella che contiene scripts accettata");
    Check(UserFolderRules.Validate(paths, NewTempDir()) is null, "cartella valida rifiutata");
    return Task.CompletedTask;
});
await Test("SettingsStore: salvataggio, rilettura e file corrotto", () =>
{
    var paths = new AppPaths(NewTempDir());
    var store = new SettingsStore(paths, NullLogger.Instance);
    store.Load();
    Check(store.Current.UserFolder is null, "valore iniziale non nullo");
    store.Save(new AppSettings { UserFolder = @"D:\Script Condivisi" });

    var reloaded = new SettingsStore(paths, NullLogger.Instance);
    reloaded.Load();
    Equal(@"D:\Script Condivisi", reloaded.Current.UserFolder, "rilettura");

    File.WriteAllText(paths.SettingsFile, "{ non json");
    var broken = new SettingsStore(paths, NullLogger.Instance);
    broken.Load();
    Check(broken.Current.UserFolder is null, "corrotto non azzerato");
    Check(Directory.GetFiles(paths.BaseDirectory, "settings.json.bad-*").Length == 1, "copia .bad assente");
    return Task.CompletedTask;
});

Console.WriteLine("\nMainPresenter: Cartella Utente");
await Test("scelta valida: salva le impostazioni e imposta la cartella nel catalogo", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    var folder = NewTempDir();
    h.View.FolderDialogResult = folder;
    h.View.RaiseChooseUserFolder();
    await Task.Delay(100);
    Equal(Path.GetFullPath(folder), h.Settings.Current.UserFolder, "impostazione salvata");
    Check(h.Catalog.SetUserFolderCalls.SequenceEqual([Path.GetFullPath(folder)]), "catalogo non aggiornato");
    Check(h.View.LastUserFolderInfo is { Available: true }, "stato vista non aggiornato");
    Check(h.View.Errors.Count == 0, "errore inatteso");
});
await Test("scelta non valida: errore mostrato, nulla salvato", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.View.FolderDialogResult = Path.Combine(NewTempDir(), "inesistente");
    h.View.RaiseChooseUserFolder();
    await Task.Delay(100);
    Check(h.View.Errors.Count == 1, "errore non mostrato");
    Check(h.Settings.Current.UserFolder is null, "impostazione salvata nonostante l'errore");
    Equal(0, h.Catalog.SetUserFolderCalls.Count, "catalogo aggiornato nonostante l'errore");
});
await Test("scelta annullata dall'utente: nessun effetto", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.View.FolderDialogResult = null;
    h.View.RaiseChooseUserFolder();
    await Task.Delay(100);
    Check(h.View.Errors.Count == 0 && h.Catalog.SetUserFolderCalls.Count == 0, "effetti inattesi");
});
await Test("rimozione: chiede conferma, azzera impostazione e catalogo", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.Settings.Save(new AppSettings { UserFolder = NewTempDir() });
    h.View.ConfirmAnswer = true;
    h.View.RaiseClearUserFolder();
    await Task.Delay(100);
    Check(h.Settings.Current.UserFolder is null, "impostazione non azzerata");
    Check(h.Catalog.SetUserFolderCalls.SequenceEqual(new string?[] { null }), "catalogo non azzerato");
});
await Test("rimozione rifiutata o senza cartella impostata: nessun effetto", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    h.View.RaiseClearUserFolder();
    await Task.Delay(100);
    Equal(0, h.View.ConfirmCalls, "conferma chiesta senza cartella impostata");

    var folder = NewTempDir();
    h.Settings.Save(new AppSettings { UserFolder = folder });
    h.View.ConfirmAnswer = false;
    h.View.RaiseClearUserFolder();
    await Task.Delay(100);
    Equal(folder, h.Settings.Current.UserFolder, "impostazione cambiata nonostante il rifiuto");
});
await Test("avvio: applica la cartella salvata e avvisa se non raggiungibile", async () =>
{
    var h = new PresenterHarness(NewTempDir());
    var folder = Path.Combine(NewTempDir(), "scollegata");
    h.Settings.Save(new AppSettings { UserFolder = folder });
    h.Catalog.IsUserFolderAvailable = false;
    await h.Presenter.InitializeAsync();
    Check(h.Catalog.SetUserFolderCalls.SequenceEqual([folder]), "cartella salvata non applicata all'avvio");
    Check(h.View.Console.Any(l => l.Contains("Cartella Utente non raggiungibile")), "avviso mancante");
    Check(h.View.LastUserFolderInfo is { Available: false }, "stato vista errato");
});

Console.WriteLine("\nApri nell'editor (Notepad++)");
PresenterHarness EditorHarness(string root, out string entryPoint)
{
    var h = new PresenterHarness(root);
    entryPoint = Path.Combine(root, "Demo", "Demo.py");
    Directory.CreateDirectory(Path.GetDirectoryName(entryPoint)!);
    File.WriteAllText(entryPoint, "print(1)");
    return h;
}
await Test("percorso editor salvato e valido: apre l'entry-point senza ricerca né domande", async () =>
{
    var root = NewTempDir();
    var h = EditorHarness(root, out var entry);
    var exe = Path.Combine(root, "mio-editor.exe");
    File.WriteAllText(exe, "x");
    h.Settings.Save(new AppSettings { EditorPath = exe });
    h.Editor.Default = "altro-percorso.exe";
    h.View.RaiseOpenInEditor("Demo");
    await Task.Delay(100);
    Check(h.Editor.Opened.SequenceEqual([(exe, entry)]), "editor/file errati");
    Equal(0, h.View.EditorDialogCalls, "dialogo mostrato inutilmente");
});
await Test("percorso non salvato: usa il rilevamento automatico senza salvare nulla", async () =>
{
    var root = NewTempDir();
    var h = EditorHarness(root, out var entry);
    h.Editor.Default = Path.Combine(root, "npp.exe");
    h.View.RaiseOpenInEditor("Demo");
    await Task.Delay(100);
    Check(h.Editor.Opened.SequenceEqual([(h.Editor.Default, entry)]), "apertura errata");
    Check(h.Settings.Current.EditorPath is null, "percorso rilevato salvato");
    Equal(0, h.View.EditorDialogCalls, "dialogo mostrato");
});
await Test("editor non trovato: chiede il file, lo salva e apre", async () =>
{
    var root = NewTempDir();
    var h = EditorHarness(root, out var entry);
    var exe = Path.Combine(root, "scelto.exe");
    File.WriteAllText(exe, "x");
    h.View.EditorDialogResult = exe;
    h.View.RaiseOpenInEditor("Demo");
    await Task.Delay(100);
    Equal(exe, h.Settings.Current.EditorPath, "scelta non salvata");
    Check(h.Editor.Opened.SequenceEqual([(exe, entry)]), "apertura errata");
    Check(h.View.Infos.Count == 1, "avviso preventivo mancante");
});
await Test("editor non trovato e scelta annullata: nessuna apertura", async () =>
{
    var h = EditorHarness(NewTempDir(), out _);
    h.View.EditorDialogResult = null;
    h.View.RaiseOpenInEditor("Demo");
    await Task.Delay(100);
    Equal(0, h.Editor.Opened.Count, "apertura inattesa");
    Check(h.Settings.Current.EditorPath is null && h.View.Errors.Count == 0, "effetti inattesi");
});
await Test("percorso salvato non più esistente: ricade su rilevamento e domanda", async () =>
{
    var root = NewTempDir();
    var h = EditorHarness(root, out var entry);
    h.Settings.Save(new AppSettings { EditorPath = Path.Combine(root, "disinstallato.exe") });
    h.Editor.Default = Path.Combine(root, "trovato.exe");
    h.View.RaiseOpenInEditor("Demo");
    await Task.Delay(100);
    Check(h.Editor.Opened.SequenceEqual([(h.Editor.Default, entry)]), "apertura errata");
});
await Test("errori: script sconosciuto, file mancante, avvio dell'editor fallito", async () =>
{
    var root = NewTempDir();
    var h = EditorHarness(root, out var entry);
    h.Editor.Default = Path.Combine(root, "npp.exe");

    h.View.RaiseOpenInEditor("NonEsiste");
    await Task.Delay(100);
    Equal(1, h.View.Errors.Count, "errori dopo script sconosciuto");

    h.Editor.ThrowOnOpen = new System.ComponentModel.Win32Exception("avvio impossibile");
    h.View.RaiseOpenInEditor("Demo");
    await Task.Delay(100);
    Equal(2, h.View.Errors.Count, "errori dopo avvio fallito");

    h.Editor.ThrowOnOpen = null;
    File.Delete(entry);
    h.View.RaiseOpenInEditor("Demo");
    await Task.Delay(100);
    Equal(3, h.View.Errors.Count, "errori dopo file mancante");
    Equal(0, h.Editor.Opened.Count, "apertura nonostante gli errori");
});
await Test("NotepadPlusPlusLauncher: ricerca senza eccezioni e avvio con argomenti", () =>
{
    var launcher = new NotepadPlusPlusLauncher();
    _ = launcher.FindDefaultEditor(); // su Linux null, su Windows il percorso o null: non deve sollevare
    if (File.Exists("/bin/echo"))
    {
        launcher.Open("/bin/echo", "file con spazi.py");
    }
    try { launcher.Open("percorso-inesistente-xyz", "f.py"); throw new InvalidOperationException("nessuna eccezione"); }
    catch (System.ComponentModel.Win32Exception) { }
    return Task.CompletedTask;
});

Console.WriteLine($"\n{executed - failures}/{executed} test superati.");
return failures == 0 ? 0 : 1;

// ============================== doppioni di test ==============================

sealed class FakeEnvironment(string pythonExe, string supportDirectory) : IPythonEnvironmentManager
{
    public string PythonExecutablePath { get; } = pythonExe;
    public PythonSupportScripts SupportScripts { get; } = new(supportDirectory);
    public bool IsRuntimeReady() => true;
    public Task EnsureRuntimeAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct) => Task.CompletedTask;
    public Task RepairRuntimeAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct) => Task.CompletedTask;
}

sealed class FakeExecutor(Func<ProcessSpec, ProcessResult> behavior) : IProcessExecutor
{
    public List<ProcessSpec> Calls { get; } = [];
    public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct)
    {
        Calls.Add(spec);
        return Task.FromResult(behavior(spec));
    }
}

sealed class FakeDownloader : IFileDownloader
{
    public bool Fail { get; set; }
    public Task DownloadAsync(Uri source, string destinationPath, IProgress<double>? progress, CancellationToken ct)
    {
        if (Fail) throw new HttpRequestException("rete assente");
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        if (destinationPath.EndsWith(".zip"))
        {
            using var zip = System.IO.Compression.ZipFile.Open(destinationPath, System.IO.Compression.ZipArchiveMode.Create);
            zip.CreateEntry("python.exe");
            var pth = zip.CreateEntry("python312._pth");
            using var writer = new StreamWriter(pth.Open());
            writer.Write("python312.zip\n.\n\n#import site\n");
        }
        else File.WriteAllText(destinationPath, "# get-pip");
        progress?.Report(1);
        return Task.CompletedTask;
    }
}

sealed class FakeEditorLauncher : IEditorLauncher
{
    public string? Default { get; set; }
    public Exception? ThrowOnOpen { get; set; }
    public List<(string Editor, string File)> Opened { get; } = [];
    public string? FindDefaultEditor() => Default;
    public void Open(string editorPath, string filePath)
    {
        if (ThrowOnOpen is not null) throw ThrowOnOpen;
        Opened.Add((editorPath, filePath));
    }
}

sealed class FakeProvisioner : IDependencyProvisioner
{
    public Func<ScriptInfo, ProvisioningResult> Result { get; set; } = s => new ProvisioningResult(s.Id, [], [], []);
    public Task<ProvisioningResult> ProvisionAsync(ScriptInfo script, IProgress<string>? progress, CancellationToken ct) =>
        Task.FromResult(Result(script));
}

sealed class FakeRunner : IScriptRunner
{
    public event EventHandler<ScriptOutputEventArgs>? OutputReceived;
    public int Runs { get; private set; }
    public int StopAllCalls { get; private set; }
    public int RunningCountValue { get; set; }
    public int RunningCount => RunningCountValue;
    public Task<ScriptRunResult> RunAsync(ScriptInfo script, IReadOnlyList<string>? arguments, CancellationToken ct)
    {
        Runs++;
        OutputReceived?.Invoke(this, new ScriptOutputEventArgs(Guid.NewGuid(), script.Id, OutputStream.StandardOutput, "ciao"));
        return Task.FromResult(new ScriptRunResult(Guid.NewGuid(), script.Id, 0, TimeSpan.FromSeconds(1), false));
    }
    public Task StopAllAsync() { StopAllCalls++; RunningCountValue = 0; return Task.CompletedTask; }
}

sealed class FakeCatalog(params ScriptInfo[] scripts) : IScriptCatalogService
{
    public IReadOnlyList<ScriptInfo> Scripts { get; } = scripts;
    public string? UserFolder { get; private set; }
    public bool IsUserFolderAvailable { get; set; } = true;
    public List<string?> SetUserFolderCalls { get; } = [];
    public void SetUserFolder(string? path) { SetUserFolderCalls.Add(path); UserFolder = path; }
    public event EventHandler? CatalogChanged { add { } remove { } }
    public void Start() { }
    public void Refresh() { }
    public bool TryGet(string scriptId, out ScriptInfo script)
    {
        script = Scripts.FirstOrDefault(s => s.Id == scriptId)!;
        return script is not null;
    }
    public void Dispose() { }
}

sealed class FakeView : IMainView
{
    public event EventHandler? ViewLoaded { add { } remove { } }
    public event EventHandler? RunRequested { add { } remove { } }
    public event EventHandler? StopRequested { add { } remove { } }
    public event EventHandler? RefreshCatalogRequested { add { } remove { } }
    public event EventHandler? RepairRuntimeRequested { add { } remove { } }
    public event EventHandler? OpenScriptsFolderRequested { add { } remove { } }
    public event EventHandler? AddShortcutRequested;
    public event EventHandler? ChooseUserFolderRequested;
    public event EventHandler? ClearUserFolderRequested;
    public event EventHandler<string>? OpenInEditorRequested;
    public event EventHandler<string>? ShortcutInvoked { add { } remove { } }
    public event EventHandler<string>? ShortcutEditRequested { add { } remove { } }
    public event EventHandler<string>? ShortcutRemoveRequested { add { } remove { } }
    public event EventHandler<CancelEventArgs>? ClosingRequested;

    // NUOVO: evento per il drag & drop
    public event EventHandler<IReadOnlyList<string>>? ScriptsDropped;

    public string? SelectedScriptId => "Demo";
    public List<string> Console { get; } = [];
    public List<string> Errors { get; } = [];
    public List<bool> RunningStates { get; } = [];
    public bool ConfirmAnswer { get; set; } = true;
    public ShortcutDraft? DialogResult { get; set; }
    public TaskCompletionSource Closed { get; } = new();

    public void RaiseClosing(CancelEventArgs e) => ClosingRequested?.Invoke(this, e);
    public void RaiseAddShortcut() => AddShortcutRequested?.Invoke(this, EventArgs.Empty);
    public void RaiseChooseUserFolder() => ChooseUserFolderRequested?.Invoke(this, EventArgs.Empty);
    public void RaiseClearUserFolder() => ClearUserFolderRequested?.Invoke(this, EventArgs.Empty);
    public void RaiseOpenInEditor(string id) => OpenInEditorRequested?.Invoke(this, id);

    // NUOVO: helper per simulare un drop nei test
    public void RaiseScriptsDropped(params string[] paths) => ScriptsDropped?.Invoke(this, paths);

    public string? EditorDialogResult { get; set; }
    public int EditorDialogCalls { get; private set; }
    public List<string> Infos { get; } = [];
    public string? ShowEditorDialog() { EditorDialogCalls++; return EditorDialogResult; }
    public string? FolderDialogResult { get; set; }
    public int ConfirmCalls { get; private set; }
    public (string? Path, bool Available)? LastUserFolderInfo { get; private set; }
    public string? ShowFolderDialog(string? initialPath) => FolderDialogResult;
    public void SetUserFolderInfo(string? path, bool isAvailable) => LastUserFolderInfo = (path, isAvailable);

    public void SetScripts(IReadOnlyList<ScriptInfo> scripts) { }
    public void SetShortcuts(IReadOnlyList<QuickLaunchItem> items) { }
    public void AppendConsole(string text, ConsoleLineKind kind) { lock (Console) Console.Add(text); }
    public void SetStatus(string text) { }
    public void SetProgress(double? fraction) { }
    public void SetBusy(bool busy) { }
    public void SetRunning(bool anyScriptRunning) => RunningStates.Add(anyScriptRunning);
    public void ShowError(string message) => Errors.Add(message);
    public void ShowInfo(string message) => Infos.Add(message);
    public bool Confirm(string message) { ConfirmCalls++; return ConfirmAnswer; }
    public ShortcutDraft? ShowShortcutDialog(IReadOnlyList<ScriptInfo> scripts, ShortcutDraft? initial) => DialogResult;
    public void OpenFolder(string path) { }
    public void Post(Action action) => action();
    public void CloseView() => Closed.TrySetResult();
}

sealed class PresenterHarness
{
    public PresenterHarness(string root)
    {
        var paths = new AppPaths(root);
        var script = new ScriptInfo("Demo", "Demo", Path.Combine(root, "Demo"), Path.Combine(root, "Demo", "Demo.py"), null);
        View = new FakeView();
        Provisioner = new FakeProvisioner();
        Runner = new FakeRunner();
        Shortcuts = new ShortcutManager(paths, NullLogger.Instance);
        Shortcuts.Load();
        Editor = new FakeEditorLauncher();
        Settings = new SettingsStore(paths, NullLogger.Instance);
        Settings.Load();
        Catalog = new FakeCatalog(script);
        Paths = paths;
        Presenter = new MainPresenter(
            View, new FakeEnvironment("python3", Path.Combine(root, "support")), Catalog,
            Shortcuts, Provisioner, Runner, Settings, Editor, paths, NullLogger.Instance);
    }

    public FakeView View { get; }
    public FakeProvisioner Provisioner { get; }
    public FakeRunner Runner { get; }
    public ShortcutManager Shortcuts { get; }
    public SettingsStore Settings { get; }
    public FakeEditorLauncher Editor { get; }
    public FakeCatalog Catalog { get; }
    public AppPaths Paths { get; }
    public MainPresenter Presenter { get; }
}
