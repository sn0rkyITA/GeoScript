namespace GeoDesktop.Core.Environment;

/// <summary>
/// Micro-script Python di servizio scritti nel runtime (non negli script utente, che restano intatti):
/// analisi AST degli import, elenco pacchetti installati, launcher degli script.
/// </summary>
public sealed class PythonSupportScripts
{
    private const string AstImports = """
        import ast
        import json
        import sys

        def main():
            imports = set()
            errors = []
            for path in sys.argv[1:]:
                try:
                    with open(path, "rb") as handle:
                        tree = ast.parse(handle.read(), filename=path)
                except (SyntaxError, ValueError, OSError) as exc:
                    errors.append({"file": path, "message": str(exc)})
                    continue
                for node in ast.walk(tree):
                    if isinstance(node, ast.Import):
                        for alias in node.names:
                            imports.add(alias.name.split(".")[0])
                    elif isinstance(node, ast.ImportFrom):
                        if node.level == 0 and node.module:
                            imports.add(node.module.split(".")[0])
            known = set(sys.stdlib_module_names) | set(sys.builtin_module_names)
            result = {
                "imports": sorted(imports),
                "stdlib": sorted(name for name in imports if name in known),
                "errors": errors,
            }
            sys.stdout.write(json.dumps(result))

        main()
        """;

    private const string InstalledPackages = """
        import json
        from importlib import metadata

        names = set()
        for dist in metadata.distributions():
            name = dist.metadata["Name"]
            if name:
                names.add(name)
        print(json.dumps(sorted(names)))
        """;

    // Il runtime Embeddable ignora PYTHONPATH e la cartella dello script non è garantita in sys.path:
    // il launcher la inserisce esplicitamente, così gli import di moduli locali funzionano.
    private const string Launcher = """
        import os
        import runpy
        import sys

        script = os.path.abspath(sys.argv[1])
        sys.argv = [script] + sys.argv[2:]
        folder = os.path.dirname(script)
        if folder not in sys.path:
            sys.path.insert(0, folder)
        runpy.run_path(script, run_name="__main__")
        """;

    private readonly string _directory;

    public PythonSupportScripts(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    public string AstImportsPath => Path.Combine(_directory, "gd_ast_imports.py");
    public string InstalledPackagesPath => Path.Combine(_directory, "gd_installed_packages.py");
    public string LauncherPath => Path.Combine(_directory, "gd_launcher.py");

    /// <summary>Scrive (solo se mancanti o diversi) gli script di servizio. Idempotente.</summary>
    public void EnsureWritten()
    {
        Directory.CreateDirectory(_directory);
        WriteIfDifferent(AstImportsPath, AstImports);
        WriteIfDifferent(InstalledPackagesPath, InstalledPackages);
        WriteIfDifferent(LauncherPath, Launcher);
    }

    private static void WriteIfDifferent(string path, string content)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        if (File.Exists(path) && File.ReadAllText(path) == normalized) return;
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, normalized);
        File.Move(tmp, path, overwrite: true);
    }
}
