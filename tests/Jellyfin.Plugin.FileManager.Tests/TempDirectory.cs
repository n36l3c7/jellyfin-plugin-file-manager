using System;
using System.IO;
using System.Threading;

namespace Jellyfin.Plugin.FileManager.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fm-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts)
    {
        return System.IO.Path.Combine([Path, .. parts]);
    }

    public string CreateDirectory(params string[] parts)
    {
        return Directory.CreateDirectory(Combine(parts)).FullName;
    }

    public string CreateFile(string relativePath, string content = "")
    {
        var path = Combine(relativePath.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 20 && OperatingSystem.IsLinux())
            {
                // On network file systems, a deleted file goes away only when nobody has it
                // open. Programs started by other tests share open files for a moment.
                Thread.Sleep(100);
            }
        }
    }
}
