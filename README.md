# GeoDesktop

Launcher portable per Windows (C# .NET 8, Windows Forms) che esegue script Python (`.py`) su macchine
senza Python installato. Nessuna modifica a registro o variabili d'ambiente: tutto vive nella cartella dell'app.

## Struttura della soluzione

```
GeoDesktop.sln
├── src/GeoDesktop.Core        (net8.0, senza dipendenze UI → testabile ovunque)
│   ├── Infrastructure         AppPaths, logger a rotazione, downloader atomico, esecuzione processi
│   ├── Environment            runtime Python embeddable, patch ._pth, AST, pip, provisioning
│   ├── Catalog                catalogo scripts\ (FileSystemWatcher), Avvio Veloce (JSON)
│   ├── Execution              ScriptRunner (Process senza finestra, stdout/stderr, kill dell'albero)
│   └── Presentation           IMainView (Passive View) + MainPresenter (MVP)
├── src/GeoDesktop.App         (net8.0-windows, WinForms) → GeoDesktop.exe
│   ├── Views                  MainForm, ShortcutConfigDialog, selettori Elenco/ComboBox/Menu (sempre visibili e sincronizzati)
│   └── Controls               QuickLaunchPanel, IconLoader
├── tests/GeoDesktop.Core.Tests  harness eseguibile (nessun pacchetto NuGet)
└── scripts/                   script di esempio copiati accanto all'exe
```

## Build e pubblicazione (Visual Studio 2022+ / .NET 8 SDK, su Windows)

```
dotnet build GeoDesktop.sln -c Release
dotnet publish src/GeoDesktop.App -c Release -r win-x64 -o publish
```

* Default: **framework-dependent**, exe di pochi MB, richiede il *.NET 8 Desktop Runtime* sul client.
* Client senza .NET: `dotnet publish src/GeoDesktop.App -c Release -r win-x64 -p:SelfContained=true -o publish`
  (cartella più pesante, ma nessun prerequisito).

Copia la cartella `publish\` dove vuoi: al primo avvio viene creato `runtime\` (Python Embeddable x64,
pip) scaricando da python.org / bootstrap.pypa.io. Serve la rete **solo** per questo e per i pacchetti mancanti.

## Uso

* Ogni script sta in `scripts\<Nome>\`. Entry-point (in ordine): `<Nome>.py`, `main.py`, `__main__.py`, unico `.py`.
  Icona opzionale: `icona.png|ico` o `icon.png|ico` nella stessa cartella.
* Le dipendenze si deducono dagli `import` (modulo `ast`), si filtrano stdlib e moduli locali e si installano
  in anticipo. Eccezioni di nome import→PyPI: tabella integrata (`cv2`, `PIL`, `sklearn`, `yaml`, …) estendibile con
  `package_map.json` accanto all'exe: `{ "miolib": "mia-libreria" }`.
* Lo script gira con `WorkingDirectory = scripts\<Nome>\`; la sua cartella è in `sys.path` (import di moduli locali).
* **Avvio Veloce**: `＋ Aggiungi`, tasto destro su un pulsante per modificare/rimuovere. Persistenza in `user_shortcuts.json`;
  le icone scelte vengono copiate in `icons\` (l'app resta spostabile).
* Menu: **File · Script** (Avvia, Ferma, *Catalogo*, Aggiorna catalogo, Apri cartella) **· Strumenti** (Console, Ripara runtime) **· ?**.
* *Strumenti › Ripara runtime* ricostruisce `runtime\`. Log in `logs\` (`geodesktop.log`, `runs.log`, rotazione 1 MB × 5).

## Test

```
dotnet run --project tests/GeoDesktop.Core.Tests
```
Include test di integrazione con un vero interprete (`python3`, oppure `GEODESKTOP_TEST_PYTHON=<percorso>`).

## Limiti noti

* Python Embeddable non include `tkinter`, `venv` né `ensurepip`: gli script che li usano non girano.
* Pacchetti senza wheel Windows (da compilare) non sono installabili: l'avvio viene bloccato con messaggio chiaro.
* La versione di Python è in `PythonRuntimeOptions.Version` (default 3.12.8).
