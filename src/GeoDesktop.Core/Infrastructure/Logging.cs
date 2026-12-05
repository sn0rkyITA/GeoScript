using System.Globalization;

namespace GeoDesktop.Core.Infrastructure;

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}

public sealed class NullLogger : IAppLogger
{
    public static readonly NullLogger Instance = new();
    private NullLogger() { }
    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message, Exception? exception = null) { }
}

/// <summary>
/// Logger su file con rotazione per dimensione (geodesktop.log, geodesktop.1.log, ...).
/// Thread-safe; il logging non solleva mai eccezioni verso il chiamante.
/// </summary>
public sealed class FileAppLogger : IAppLogger
{
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _baseName;
    private readonly string _extension;
    private readonly long _maxBytes;
    private readonly int _maxFiles;

    public FileAppLogger(string directory, string fileName = "geodesktop.log", long maxBytes = 1_048_576, int maxFiles = 5)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFiles, 1);
        _directory = directory;
        _baseName = Path.GetFileNameWithoutExtension(fileName);
        _extension = Path.GetExtension(fileName);
        _maxBytes = maxBytes;
        _maxFiles = maxFiles;
    }

    private string CurrentPath => Path.Combine(_directory, _baseName + _extension);
    private string RolledPath(int index) => Path.Combine(_directory, $"{_baseName}.{index}{_extension}");

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}{System.Environment.NewLine}{exception}");

    private void Write(string level, string message)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{System.Environment.NewLine}");
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                RollIfNeeded();
                File.AppendAllText(CurrentPath, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Il logging è best-effort: non deve mai interrompere l'applicazione.
            }
        }
    }

    private void RollIfNeeded()
    {
        var current = new FileInfo(CurrentPath);
        if (!current.Exists || current.Length < _maxBytes) return;

        var oldest = RolledPath(_maxFiles);
        if (File.Exists(oldest)) File.Delete(oldest);
        for (var i = _maxFiles - 1; i >= 1; i--)
        {
            var from = RolledPath(i);
            if (File.Exists(from)) File.Move(from, RolledPath(i + 1), overwrite: true);
        }
        File.Move(CurrentPath, RolledPath(1), overwrite: true);
    }
}
