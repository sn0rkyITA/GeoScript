namespace GeoDesktop.Core.Environment;

/// <summary>
/// Micro-script Python di servizio scritti nel runtime (non negli script utente, che restano intatti).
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
            external = sorted(imports - known)
            stdlib = sorted(imports & known)
            sys.stdout.write(json.dumps({
                "imports": sorted(imports),
                "external": external,
                "stdlib": stdlib,
                "errors": errors,
            }))

        main()
        """;

    private const string InstalledPackages = """
        import json
        from importlib import metadata

        result = {}
        for dist in metadata.distributions():
            name = dist.metadata["Name"]
            if name:
                result[name] = dist.version
        print(json.dumps(result))
        """;

    private const string Distributions = """
        import json
        from importlib import metadata

        result = {}
        for import_name, dists in metadata.packages_distributions().items():
            result[import_name] = list(dists)
        print(json.dumps(result))
        """;

    private const string QueryMetadata = """
        import importlib.metadata as md
        import json
        import sys

        name = sys.argv[1]
        try:
            dist = md.distribution(name)
            print(json.dumps({
                "found": True,
                "name": dist.metadata["Name"],
                "version": dist.version,
                "requires": list(dist.requires or []),
            }))
        except md.PackageNotFoundError:
            print(json.dumps({"found": False}))
        """;

    // Verifica che l'import risolva alla distribuzione prevista.
    // Regole:
    //  - normalizzazione PEP 503 (maiuscole/minuscole, -/._ equivalenti)
    //  - una corrispondenza "diretta" è sufficiente
    //  - per i metapackage (es. PySide6 -> PySide6_Addons/Essentials), accetta anche
    //    se una dipendenza diretta della distribuzione attesa fornisce il modulo
    private const string VerifyImports = """
        import importlib
        import importlib.metadata as md
        import json
        import re
        import sys

        _NORM = re.compile(r"[-_.]+")

        def normalize(name):
            return _NORM.sub("-", name).lower()

        def req_dist_name(req):
            base = req.split(";")[0].strip()
            base = base.split("[")[0].strip()
            for sep in (">=", "<=", "==", "!=", "~=", ">", "<", "="):
                if sep in base:
                    base = base.split(sep)[0].strip()
                    break
            return base.strip()

        def verify(module, expected):
            try:
                m = importlib.import_module(module)
            except Exception as exc:
                return {"ok": False, "error": str(exc),
                        "distributions": [], "expected": sorted(expected)}

            origin = getattr(m, "__file__", None)
            if origin is None:
                path = getattr(m, "__path__", None)
                origin = path[0] if path else None

            actual = md.packages_distributions().get(module, [])
            actual_norm = {normalize(a) for a in actual}
            expected_norm = {normalize(e) for e in expected}

            if not expected_norm:
                return {"ok": True, "origin": origin,
                        "distributions": sorted(actual), "expected": []}

            if expected_norm & actual_norm:
                return {"ok": True, "origin": origin, "via": "direct",
                        "distributions": sorted(actual), "expected": sorted(expected)}

            # metapackage: la distribuzione attesa è installata, e una sua
            # dipendenza diretta fornisce il modulo importato.
            for exp in expected:
                try:
                    reqs = md.requires(exp) or []
                except md.PackageNotFoundError:
                    continue
                deps = {normalize(req_dist_name(r)) for r in reqs if r.strip()}
                if deps & actual_norm:
                    return {"ok": True, "origin": origin, "via": exp,
                            "distributions": sorted(actual), "expected": sorted(expected)}

            return {"ok": False, "origin": origin,
                    "distributions": sorted(actual), "expected": sorted(expected)}

        module = sys.argv[1]
        expected = sys.argv[2].split(",") if len(sys.argv) > 2 and sys.argv[2] else []
        print(json.dumps(verify(module, expected)))
        """;

    private const string RuntimeInfo = """
        import json
        import sys
        import sysconfig

        paths = sysconfig.get_paths()
        print(json.dumps({
            "prefix": sys.prefix,
            "executable": sys.executable,
            "purelib": paths.get("purelib"),
            "platlib": paths.get("platlib"),
            "stdlib": paths.get("stdlib"),
        }))
        """;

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
    public string DistributionsPath => Path.Combine(_directory, "gd_distributions.py");
    public string QueryMetadataPath => Path.Combine(_directory, "gd_query_metadata.py");
    public string VerifyImportsPath => Path.Combine(_directory, "gd_verify_imports.py");
    public string RuntimeInfoPath => Path.Combine(_directory, "gd_runtime_info.py");
    public string LauncherPath => Path.Combine(_directory, "gd_launcher.py");

    /// <summary>Scrive (solo se mancanti o diversi) gli script di servizio. Idempotente.</summary>
    public void EnsureWritten()
    {
        Directory.CreateDirectory(_directory);
        WriteIfDifferent(AstImportsPath, AstImports);
        WriteIfDifferent(InstalledPackagesPath, InstalledPackages);
        WriteIfDifferent(DistributionsPath, Distributions);
        WriteIfDifferent(QueryMetadataPath, QueryMetadata);
        WriteIfDifferent(VerifyImportsPath, VerifyImports);
        WriteIfDifferent(RuntimeInfoPath, RuntimeInfo);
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