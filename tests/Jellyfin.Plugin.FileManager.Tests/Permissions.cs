using System;
using System.IO;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Reads and sets Unix permissions in tests that already skipped Windows.
/// </summary>
internal static class Permissions
{
    public static void Set(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }

    public static UnixFileMode Get(string path)
    {
        return OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(path);
    }
}
