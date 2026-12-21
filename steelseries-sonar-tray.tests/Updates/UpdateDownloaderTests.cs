using System.IO.Compression;
using System.Security.Cryptography;
using SonarQuickMixer.Updates;

namespace SonarQuickMixer.Tests.Updates;

public sealed class UpdateDownloaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SonarQuickMixerTests", Guid.NewGuid().ToString("N"));

    public UpdateDownloaderTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void ExtractUpdateToStagingDirectory_ZipSlipEntry_ReturnsFalseAndWritesNothingOutsideStaging()
    {
        var appDir = Path.Combine(_root, "app");
        Directory.CreateDirectory(appDir);
        var zipPath = Path.Combine(_root, "evil.zip");
        CreateZip(zipPath, ("../evil.txt", "pwned"));

        Assert.False(UpdateDownloader.ExtractUpdateToStagingDirectory(zipPath, appDir));

        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(appDir, "evil.txt")));
        Assert.False(Directory.Exists(Path.Combine(appDir, ".update_staging")));
        Assert.False(File.Exists(Path.Combine(appDir, ".update_pending")));
        Assert.False(File.Exists(zipPath));
    }

    [Fact]
    public void ExtractUpdateToStagingDirectory_ValidZip_ExtractsAndCreatesMarker()
    {
        var appDir = Path.Combine(_root, "app");
        Directory.CreateDirectory(appDir);
        var zipPath = Path.Combine(_root, "update.zip");
        CreateZip(zipPath, ("SonarQuickMixer.exe", "new-exe"), ("Presets/demo.json", "preset"));

        Assert.True(UpdateDownloader.ExtractUpdateToStagingDirectory(zipPath, appDir));

        var stagingDir = Path.Combine(appDir, ".update_staging");
        Assert.Equal("new-exe", File.ReadAllText(Path.Combine(stagingDir, "SonarQuickMixer.exe")));
        Assert.Equal("preset", File.ReadAllText(Path.Combine(stagingDir, "Presets/demo.json")));
        Assert.True(File.Exists(Path.Combine(appDir, ".update_pending")));
        Assert.False(File.Exists(zipPath));
    }

    [Fact]
    public void VerifySha256_MatchesOnlyCorrectHash()
    {
        var filePath = Path.Combine(_root, "file.bin");
        File.WriteAllText(filePath, "payload");
        var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(filePath)));
        var wrong = new string('0', 64);

        Assert.True(UpdateDownloader.VerifySha256(filePath, actual));
        Assert.True(UpdateDownloader.VerifySha256(filePath, actual.ToLowerInvariant()));
        Assert.False(UpdateDownloader.VerifySha256(filePath, wrong));
        Assert.False(UpdateDownloader.VerifySha256(filePath, "not-a-hash"));
    }

    [Fact]
    public void ParseSha256Checksum_AcceptsBareAndFileFormat()
    {
        var hash = new string('a', 64);

        Assert.Equal(hash, UpdateDownloader.ParseSha256Checksum(hash));
        Assert.Equal(hash, UpdateDownloader.ParseSha256Checksum($"{hash}  SonarQuickMixer-v1.4.0-single.zip\n"));
        Assert.Null(UpdateDownloader.ParseSha256Checksum("abc  file.zip"));
        Assert.Null(UpdateDownloader.ParseSha256Checksum(new string('z', 64)));
    }

    private static void CreateZip(string zipPath, params (string Name, string Content)[] entries)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }
}
