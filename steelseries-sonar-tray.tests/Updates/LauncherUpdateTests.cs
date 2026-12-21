using SonarQuickMixer.Updates;

namespace SonarQuickMixer.Tests.Updates;

public sealed class LauncherUpdateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SonarQuickMixerTests", Guid.NewGuid().ToString("N"));

    public LauncherUpdateTests()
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
    public void ApplyUpdateFiles_WhenTargetIsLocked_RollsBackAndLeavesNoPartialFiles()
    {
        var appDir = Path.Combine(_root, "app");
        var stagingDir = Path.Combine(_root, "staging");
        Write(appDir, "SonarQuickMixer.exe", "old-exe");
        Write(appDir, "Presets/demo.json", "old-preset");
        Write(stagingDir, "SonarQuickMixer.exe", "new-exe");
        Write(stagingDir, "Presets/demo.json", "new-preset");
        Write(stagingDir, "new-file.txt", "new");

        using (var lockedExe = new FileStream(
            Path.Combine(appDir, "SonarQuickMixer.exe"),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            Assert.False(Launcher.ApplyUpdateFiles(stagingDir, appDir));
        }

        Assert.Equal("old-exe", File.ReadAllText(Path.Combine(appDir, "SonarQuickMixer.exe")));
        Assert.Equal("old-preset", File.ReadAllText(Path.Combine(appDir, "Presets/demo.json")));
        Assert.False(File.Exists(Path.Combine(appDir, "new-file.txt")));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(appDir, "*", SearchOption.AllDirectories),
            path => path.EndsWith(".backup") || path.EndsWith(".update_tmp"));
    }

    [Fact]
    public void ApplyPendingUpdate_OnSuccess_CopiesFilesRemovesMarkerAndStaging()
    {
        var appDir = Path.Combine(_root, "app");
        var stagingDir = Path.Combine(appDir, ".update_staging");
        Write(appDir, "SonarQuickMixer.exe", "old-exe");
        Write(appDir, "Presets/demo.json", "old-preset");
        Write(stagingDir, "SonarQuickMixer.exe", "new-exe");
        Write(stagingDir, "Presets/demo.json", "new-preset");
        File.WriteAllText(Path.Combine(appDir, ".update_pending"), stagingDir);

        Assert.True(Launcher.ApplyPendingUpdate(appDir + Path.DirectorySeparatorChar));

        Assert.Equal("new-exe", File.ReadAllText(Path.Combine(appDir, "SonarQuickMixer.exe")));
        Assert.Equal("new-preset", File.ReadAllText(Path.Combine(appDir, "Presets/demo.json")));
        Assert.False(File.Exists(Path.Combine(appDir, ".update_pending")));
        Assert.False(Directory.Exists(stagingDir));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(appDir, "*", SearchOption.AllDirectories),
            path => path.EndsWith(".backup") || path.EndsWith(".update_tmp"));
    }

    [Fact]
    public void ApplyPendingUpdate_WhenCopyFails_KeepsMarkerAndStaging()
    {
        var appDir = Path.Combine(_root, "app");
        var stagingDir = Path.Combine(appDir, ".update_staging");
        Write(appDir, "SonarQuickMixer.exe", "old-exe");
        Write(appDir, "Presets/demo.json", "old-preset");
        Write(stagingDir, "SonarQuickMixer.exe", "new-exe");
        Write(stagingDir, "Presets/demo.json", "new-preset");
        var markerPath = Path.Combine(appDir, ".update_pending");
        File.WriteAllText(markerPath, stagingDir);

        using (var lockedExe = new FileStream(
            Path.Combine(appDir, "SonarQuickMixer.exe"),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            Assert.False(Launcher.ApplyPendingUpdate(appDir));
        }

        Assert.True(File.Exists(markerPath));
        Assert.True(Directory.Exists(stagingDir));
        Assert.Equal("old-exe", File.ReadAllText(Path.Combine(appDir, "SonarQuickMixer.exe")));
        Assert.Equal("old-preset", File.ReadAllText(Path.Combine(appDir, "Presets/demo.json")));
    }

    [Fact]
    public void ApplyPendingUpdate_WhenStagingMissingExecutable_RemovesMarker()
    {
        var appDir = Path.Combine(_root, "app");
        var stagingDir = Path.Combine(appDir, ".update_staging");
        Write(appDir, "SonarQuickMixer.exe", "old-exe");
        Write(stagingDir, "Presets/demo.json", "new-preset");
        var markerPath = Path.Combine(appDir, ".update_pending");
        File.WriteAllText(markerPath, stagingDir);

        Assert.False(Launcher.ApplyPendingUpdate(appDir));

        Assert.False(File.Exists(markerPath));
        Assert.Equal("old-exe", File.ReadAllText(Path.Combine(appDir, "SonarQuickMixer.exe")));
        Assert.False(File.Exists(Path.Combine(appDir, "Presets/demo.json")));
    }

    [Fact]
    public void CleanupStaleUpdateFiles_RemovesBackupsTempsAndUnusedStaging()
    {
        var appDir = Path.Combine(_root, "app");
        Write(appDir, "SonarQuickMixer.exe", "exe");
        Write(appDir, "SonarQuickMixer.exe.backup", "old-exe");
        Write(appDir, "Presets/demo.json", "preset");
        Write(appDir, "Presets/demo.json.backup", "old-preset");
        Write(appDir, "stale.update_tmp", "tmp");
        Write(appDir, ".update_staging/SonarQuickMixer.exe", "staged");

        Launcher.CleanupStaleUpdateFiles(appDir);

        Assert.True(File.Exists(Path.Combine(appDir, "SonarQuickMixer.exe")));
        Assert.True(File.Exists(Path.Combine(appDir, "Presets/demo.json")));
        Assert.False(File.Exists(Path.Combine(appDir, "SonarQuickMixer.exe.backup")));
        Assert.False(File.Exists(Path.Combine(appDir, "Presets/demo.json.backup")));
        Assert.False(File.Exists(Path.Combine(appDir, "stale.update_tmp")));
        Assert.False(Directory.Exists(Path.Combine(appDir, ".update_staging")));
    }

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
