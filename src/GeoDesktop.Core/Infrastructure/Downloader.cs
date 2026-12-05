namespace GeoDesktop.Core.Infrastructure;

public interface IFileDownloader
{
    /// <param name="progress">Frazione 0..1 (solo se il server comunica la dimensione).</param>
    Task DownloadAsync(Uri source, string destinationPath, IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>Download asincrono e atomico: scrive su ".part" e rinomina solo a download completato.</summary>
public sealed class HttpFileDownloader(HttpClient client) : IFileDownloader
{
    private readonly HttpClient _client = client ?? throw new ArgumentNullException(nameof(client));

    public async Task DownloadAsync(Uri source, string destinationPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var partPath = destinationPath + ".part";

        try
        {
            using var response = await _client
                .GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    readTotal += read;
                    if (total is > 0) progress?.Report((double)readTotal / total.Value);
                }
            }

            File.Move(partPath, destinationPath, overwrite: true);
            progress?.Report(1.0);
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
