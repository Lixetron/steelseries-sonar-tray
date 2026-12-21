using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace SonarQuickMixer.Updates;

/// <summary>
/// Downloads and applies application updates from GitHub releases.
/// </summary>
public sealed class UpdateDownloader : IDisposable
{
    private const string Owner = "lixetron";
    private const string Repo = "steelseries-sonar-tray";

    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    private CancellationTokenSource? _cancellationTokenSource;

    public UpdateDownloader()
    {
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("SonarQuickMixer-Updater");
    }

    /// <summary>
    /// Downloads the latest release ZIP from GitHub.
    /// Reports progress via the provided action.
    /// </summary>
    public async Task<string?> DownloadLatestReleaseAsync(
        Version targetVersion,
        Action<(long downloaded, long total)>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        string? tempPath = null;

        try
        {
            var expectedSha256 = await DownloadExpectedSha256Async(targetVersion, _cancellationTokenSource.Token)
                .ConfigureAwait(false);
            if (expectedSha256 is null)
            {
                return null;
            }

            var releaseUri = GetReleaseDownloadUri(targetVersion);

            var response = await _httpClient.GetAsync(
                releaseUri,
                HttpCompletionOption.ResponseHeadersRead,
                _cancellationTokenSource.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var contentLength = response.Content.Headers.ContentLength ?? 0;
            tempPath = Path.Combine(Path.GetTempPath(), $"SonarQuickMixer-{targetVersion}.zip");

            await using (var contentStream = await response.Content
                .ReadAsStreamAsync(_cancellationTokenSource.Token)
                .ConfigureAwait(false))
            {
                await using (var fileStream = new FileStream(
                    tempPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None))
                {
                    var buffer = new byte[8192];
                    var totalRead = 0L;
                    int read;

                    while ((read = await contentStream
                        .ReadAsync(buffer, 0, buffer.Length, _cancellationTokenSource.Token)
                        .ConfigureAwait(false)) > 0)
                    {
                        await fileStream.WriteAsync(buffer, 0, read, _cancellationTokenSource.Token)
                            .ConfigureAwait(false);
                        totalRead += read;
                        onProgress?.Invoke((totalRead, contentLength));
                    }
                }
            }

            if (!VerifySha256(tempPath, expectedSha256))
            {
                TryDeleteFile(tempPath);
                return null;
            }

            return tempPath;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            return null;
        }
        catch
        {
            TryDeleteFile(tempPath);
            return null;
        }
        finally
        {
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }

    /// <summary>
    /// Extracts the downloaded ZIP to a temporary update directory.
    /// The launcher will apply these files on next startup.
    /// </summary>
    public static bool ExtractUpdateToStagingDirectory(string zipPath) =>
        ExtractUpdateToStagingDirectory(zipPath, AppContext.BaseDirectory);

    internal static bool ExtractUpdateToStagingDirectory(string zipPath, string appDirectory)
    {
        var updateStagingDir = Path.Combine(appDirectory, ".update_staging");
        var stagingRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(updateStagingDir))
            + Path.DirectorySeparatorChar;

        try
        {
            // Clean up old staging directory if it exists
            if (Directory.Exists(updateStagingDir))
            {
                Directory.Delete(updateStagingDir, recursive: true);
            }

            Directory.CreateDirectory(updateStagingDir);

            // Extract ZIP contents
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    var targetPath = Path.GetFullPath(Path.Combine(updateStagingDir, entry.FullName));
                    if (!targetPath.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException($"Archive entry escapes staging directory: {entry.FullName}");
                    }

                    var targetDirectory = Path.GetDirectoryName(targetPath);

                    if (!string.IsNullOrEmpty(targetDirectory))
                    {
                        Directory.CreateDirectory(targetDirectory);
                    }

                    if (entry.Name.Length > 0)
                    {
                        entry.ExtractToFile(targetPath, overwrite: true);
                    }
                }
            }

            // Clean up ZIP after extraction
            try
            {
                File.Delete(zipPath);
            }
            catch
            {
                // Non-critical
            }

            // Create marker file for launcher
            var updateMarkerPath = Path.Combine(appDirectory, ".update_pending");
            File.WriteAllText(updateMarkerPath, updateStagingDir);

            return true;
        }
        catch
        {
            try
            {
                if (Directory.Exists(updateStagingDir))
                {
                    Directory.Delete(updateStagingDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of partial extraction.
            }

            TryDeleteFile(zipPath);
            return false;
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
            // Non-critical cleanup.
        }
    }

    private async Task<string?> DownloadExpectedSha256Async(Version targetVersion, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(
                GetReleaseDownloadUri(targetVersion) + ".sha256",
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseSha256Checksum(content);
        }
        catch
        {
            return null;
        }
    }

    internal static string? ParseSha256Checksum(string content)
    {
        var token = content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (token is null || token.Length != 64 || !token.All(Uri.IsHexDigit))
        {
            return null;
        }

        return token;
    }

    internal static bool VerifySha256(string filePath, string expectedSha256)
    {
        if (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit))
        {
            return false;
        }

        using var stream = File.OpenRead(filePath);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        return actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Cancels an in-progress download.
    /// </summary>
    public void CancelDownload()
    {
        _cancellationTokenSource?.Cancel();
    }

    /// <summary>
    /// Gets the download URL for a specific release version.
    /// For self-contained single-file builds.
    /// </summary>
    private static string GetReleaseDownloadUri(Version version)
    {
        var versionTag = $"v{version.Major}.{version.Minor}.{version.Build}";
        return $"https://github.com/{Owner}/{Repo}/releases/download/{versionTag}/SonarQuickMixer-{versionTag}-single.zip";
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _cancellationTokenSource?.Dispose();
    }
}
