using System.IO;

namespace SonarQuickMixer;

/// <summary>Atomic writes and corrupt-file preservation shared by JSON stores.</summary>
internal static class JsonFileStore
{
    public static bool TryWriteAllText(string path, string content)
    {
        var tempPath = path + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(tempPath, content);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, overwrite: true);
                    return true;
                }
                catch (IOException) when (attempt < 3)
                {
                    // A concurrent reader may briefly hold the target without FILE_SHARE_DELETE.
                    Thread.Sleep(25);
                }
            }
        }
        catch
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup.
            }

            return false;
        }
    }

    /// <summary>Keeps an unreadable file aside so the next save does not erase it.</summary>
    public static void PreserveCorrupt(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Copy(path, path + ".corrupt", overwrite: true);
            }
        }
        catch
        {
            // Best-effort.
        }
    }
}
