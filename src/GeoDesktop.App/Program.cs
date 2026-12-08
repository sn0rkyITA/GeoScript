using System.Security.Cryptography;
using System.Text;
using GeoDesktop.Core.Catalog;
using GeoDesktop.Core.Environment;
using GeoDesktop.Core.Execution;
using GeoDesktop.Core.Infrastructure;
using GeoDesktop.Core.Presentation;
using GeoDesktop.UI.Views;

namespace GeoDesktop.UI;

internal static class Program
{
    /// <summary>Composition root: l'unico punto in cui si istanziano le implementazioni concrete.</summary>
    [STAThread]
    private static int Main()
    {
        var paths = AppPaths.FromAppBase();

        // Una sola istanza per cartella: due bootstrap concorrenti corromperebbero runtime e site-packages.
        using var mutex = new Mutex(true, "Local\\GeoDesktop_" + HashOf(paths.BaseDirectory), out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show("GeoDesktop è già in esecuzione da questa cartella.", "GeoDesktop", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        var logger = new FileAppLogger(paths.LogsDirectory, "geodesktop.log");
        var runLogger = new FileAppLogger(paths.LogsDirectory, "runs.log");
        Application.ThreadException += (_, e) =>
        {
            logger.Error("Eccezione non gestita (thread UI).", e.Exception);
            MessageBox.Show($"Errore non gestito:\n\n{e.Exception}", "GeoDesktop", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => logger.Error("Eccezione non gestita (dominio).", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { logger.Error("Eccezione di task non osservata.", e.Exception); e.SetObserved(); };

        using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("GeoDesktop/1.0");

        var executor = new ProcessExecutor();
        var environment = new PythonEnvironmentManager(paths, new HttpFileDownloader(httpClient), executor, logger);

        // Mapping import → distribuzione: singleton caricato una volta da package_map.json.
        var mapping = DependencyMapping.FromFile(paths.PackageMapFile);

        // PipPackageManager va creato PRIMA dell'analyzer: la cache dell'analyzer legge InstallGeneration.
        var packages = new PipPackageManager(environment, executor, logger);
        var analyzer = new DependencyAnalyzerService(environment, executor, packages, mapping, logger);
        var provisioner = new DependencyProvisioner(analyzer, packages, logger);
        var runner = new ScriptRunner(environment, runLogger);

        using var catalog = new ScriptCatalogService(paths, logger);
        var shortcuts = new ShortcutManager(paths, logger);
        var settings = new SettingsStore(paths, logger);
        var editor = new NotepadPlusPlusLauncher();

        using var form = new MainForm();
        using var presenter = new MainPresenter(form, environment, catalog, shortcuts, provisioner, runner, settings, editor, paths, logger);

        logger.Info($"GeoDesktop avviato da '{paths.BaseDirectory}'.");
        Application.Run(form);
        logger.Info("GeoDesktop chiuso.");
        return 0;
    }

    private static string HashOf(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToLowerInvariant())))[..16];
}