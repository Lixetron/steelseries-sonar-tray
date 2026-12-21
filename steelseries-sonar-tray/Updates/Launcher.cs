using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace SonarQuickMixer.Updates;

/// <summary>
/// Launcher logic: checks for pending updates and applies them before starting the main app.
/// The download is extracted into .update_staging; a helper process started from the staged
/// executable waits for the old process to exit, then swaps the files and starts the app.
/// </summary>
public static class Launcher
{
    private const string UpdateMarkerName = ".update_pending";
    private const string StagingDirectoryName = ".update_staging";
    private const string ExecutableName = "SonarQuickMixer.exe";
    private const string ApplyMutexName = "SonarQuickMixer.UpdateApply";
    private const int HelperWaitMilliseconds = 60_000;

    internal const string ApplyUpdateArg = "--apply-update";
    internal const string SkipPendingUpdateArg = "--skip-pending-update";

    /// <summary>
    /// Handles the helper command line: waits for the old process to exit, applies the
    /// staged update, and starts the app again. Returns true when running as helper.
    /// </summary>
    internal static bool TryRunApplyUpdateHelper(string[] args)
    {
        if (args.Length < 4 || args[0] != ApplyUpdateArg)
        {
            return false;
        }

        if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parentPid)
            || !long.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parentStartTicks))
        {
            return false;
        }

        var appDirectory = args[2];

        if (!WaitForProcessExit(parentPid, parentStartTicks))
        {
            return true;
        }

        if (!TryAcquireApplyMutex(out var applyMutex))
        {
            // Another helper is already applying this update and will start the app.
            return true;
        }

        try
        {
            if (File.Exists(Path.Combine(appDirectory, UpdateMarkerName)))
            {
                ApplyPendingUpdate(appDirectory);
                // Always pass --skip-pending-update: if applying failed the marker stays,
                // and without the flag the app would restart into the same failed helper loop.
                StartApplication(appDirectory);
            }
        }
        finally
        {
            try
            {
                applyMutex!.ReleaseMutex();
            }
            catch
            {
                // Mutex already released or abandoned.
            }

            applyMutex!.Dispose();
        }

        return true;
    }

    /// <summary>
    /// Starts the staged update helper for a pending update. Returns false if there is
    /// nothing to apply or the staged executable is unavailable.
    /// </summary>
    internal static bool TryStartPendingUpdate(string appDirectory)
    {
        var markerPath = Path.Combine(appDirectory, UpdateMarkerName);
        if (!File.Exists(markerPath))
        {
            return false;
        }

        try
        {
            var stagingDirectory = File.ReadAllText(markerPath).Trim();
            if (!IsUsableStagingDirectory(stagingDirectory))
            {
                TryDeleteFile(markerPath);
                return false;
            }

            var stagedExecutable = Path.Combine(stagingDirectory, ExecutableName);
            long currentStartTicks;
            using (var currentProcess = Process.GetCurrentProcess())
            {
                currentStartTicks = currentProcess.StartTime.ToUniversalTime().Ticks;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = stagedExecutable,
                WorkingDirectory = stagingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add(ApplyUpdateArg);
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add(appDirectory);
            startInfo.ArgumentList.Add(currentStartTicks.ToString(CultureInfo.InvariantCulture));

            var process = Process.Start(startInfo);
            return process is not null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to start update helper: {ex}");
            return false;
        }
    }

    /// <summary>
    /// Applies the pending update marker. The marker is removed only after all files
    /// were copied successfully; on failure it stays so the next run can retry.
    /// </summary>
    internal static bool ApplyPendingUpdate(string appDirectory)
    {
        var markerPath = Path.Combine(appDirectory, UpdateMarkerName);
        if (!File.Exists(markerPath))
        {
            return false;
        }

        try
        {
            var stagingDirectory = File.ReadAllText(markerPath).Trim();
            if (!IsUsableStagingDirectory(stagingDirectory))
            {
                TryDeleteFile(markerPath);
                return false;
            }

            if (!ApplyUpdateFiles(stagingDirectory, appDirectory))
            {
                return false;
            }

            TryDeleteFile(markerPath);
            TryDeleteDirectory(stagingDirectory);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to apply update: {ex}");
            return false;
        }
    }

    /// <summary>
    /// Copies staged files over the app directory transactionally: all files are copied to
    /// temp names first, then swapped in with backups. Returns false and rolls back if any
    /// target file is locked or copying fails.
    /// </summary>
    internal static bool ApplyUpdateFiles(string stagingDirectory, string appDirectory)
    {
        var sourceInfo = new DirectoryInfo(stagingDirectory);
        if (!sourceInfo.Exists)
        {
            return false;
        }

        var files = sourceInfo
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderBy(file => Path.GetRelativePath(stagingDirectory, file.FullName), StringComparer.Ordinal)
            .ToList();

        var tempPaths = new List<string>();
        var applied = new List<(string TargetPath, string BackupPath, bool HadOriginal)>();

        try
        {
            foreach (var file in files)
            {
                var targetPath = GetTargetPath(stagingDirectory, appDirectory, file.FullName);
                var targetDirectory = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                var tempPath = targetPath + ".update_tmp";
                file.CopyTo(tempPath, overwrite: true);
                tempPaths.Add(tempPath);
            }

            foreach (var tempPath in tempPaths)
            {
                var targetPath = tempPath[..^".update_tmp".Length];
                var hadOriginal = File.Exists(targetPath);
                string? backupPath = null;

                if (hadOriginal)
                {
                    backupPath = targetPath + ".backup";
                    File.Copy(targetPath, backupPath, overwrite: true);
                }

                try
                {
                    File.Move(tempPath, targetPath, overwrite: true);
                }
                catch
                {
                    if (backupPath is not null)
                    {
                        TryDeleteFile(backupPath);
                    }

                    throw;
                }

                applied.Add((targetPath, backupPath ?? string.Empty, hadOriginal));
            }

            foreach (var entry in applied)
            {
                if (entry.HadOriginal)
                {
                    TryDeleteFile(entry.BackupPath);
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to apply update files: {ex}");

            for (var i = applied.Count - 1; i >= 0; i--)
            {
                var entry = applied[i];
                if (entry.HadOriginal)
                {
                    try
                    {
                        File.Move(entry.BackupPath, entry.TargetPath, overwrite: true);
                    }
                    catch
                    {
                        try
                        {
                            File.Copy(entry.BackupPath, entry.TargetPath, overwrite: true);
                            TryDeleteFile(entry.BackupPath);
                        }
                        catch
                        {
                            // Keep the backup if the original cannot be restored.
                        }
                    }
                }
                else
                {
                    TryDeleteFile(entry.TargetPath);
                }
            }

            foreach (var tempPath in tempPaths)
            {
                TryDeleteFile(tempPath);
            }

            return false;
        }
    }

    /// <summary>
    /// Removes stale staging, backup and temp files left by previous update attempts.
    /// </summary>
    internal static void CleanupStaleUpdateFiles(string appDirectory)
    {
        if (!File.Exists(Path.Combine(appDirectory, UpdateMarkerName)))
        {
            TryDeleteDirectory(Path.Combine(appDirectory, StagingDirectoryName));
        }

        // Only the directories the update archive can touch: app root and Presets.
        var updateDirectories = new[] { appDirectory, Path.Combine(appDirectory, "Presets") };
        foreach (var directory in updateDirectories)
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                foreach (var backupPath in Directory.EnumerateFiles(directory, "*.backup", SearchOption.TopDirectoryOnly))
                {
                    var originalPath = backupPath[..^".backup".Length];
                    if (File.Exists(originalPath))
                    {
                        TryDeleteFile(backupPath);
                    }
                }

                foreach (var tempPath in Directory.EnumerateFiles(directory, "*.update_tmp", SearchOption.TopDirectoryOnly))
                {
                    TryDeleteFile(tempPath);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to clean stale update files: {ex}");
            }
        }
    }

    /// <summary>
    /// Creates a marker file indicating an update should be applied on next restart.
    /// This is called by UpdateService after successfully staging an update.
    /// </summary>
    internal static void MarkUpdateForNextRestart(string stagingDirectory)
    {
        var markerPath = Path.Combine(AppContext.BaseDirectory, UpdateMarkerName);
        File.WriteAllText(markerPath, stagingDirectory);
    }

    private static string GetTargetPath(string stagingDirectory, string appDirectory, string filePath)
    {
        var relativePath = Path.GetRelativePath(stagingDirectory, filePath);
        var targetPath = Path.GetFullPath(Path.Combine(appDirectory, relativePath));
        var appRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory));
        var rootPrefix = Path.EndsInDirectorySeparator(appRoot)
            ? appRoot
            : appRoot + Path.DirectorySeparatorChar;

        if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Staged file escapes app directory: {relativePath}");
        }

        return targetPath;
    }

    private static bool IsUsableStagingDirectory(string stagingDirectory) =>
        Directory.Exists(stagingDirectory)
        && File.Exists(Path.Combine(stagingDirectory, ExecutableName));

    private static bool TryAcquireApplyMutex(out Mutex? mutex)
    {
        mutex = null;
        try
        {
            var candidate = new Mutex(false, ApplyMutexName);
            try
            {
                if (candidate.WaitOne(0))
                {
                    mutex = candidate;
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                // Previous holder crashed; ownership passed to us.
                mutex = candidate;
                return true;
            }

            candidate.Dispose();
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to acquire update mutex: {ex}");
            return false;
        }
    }

    private static bool WaitForProcessExit(int processId, long expectedStartTicks)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            try
            {
                if (process.StartTime.ToUniversalTime().Ticks != expectedStartTicks)
                {
                    return true; // PID was reused by another process.
                }
            }
            catch
            {
                return true; // Not our old process.
            }

            return process.WaitForExit(HelperWaitMilliseconds);
        }
        catch (ArgumentException)
        {
            // Process already exited.
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed waiting for old process: {ex}");
            return false;
        }
    }

    private static void StartApplication(string appDirectory)
    {
        try
        {
            var executablePath = Path.Combine(appDirectory, ExecutableName);
            if (!File.Exists(executablePath))
            {
                return;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = appDirectory,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add(SkipPendingUpdateArg);
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to start application after update: {ex}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Non-critical cleanup.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Non-critical cleanup.
        }
    }
}
