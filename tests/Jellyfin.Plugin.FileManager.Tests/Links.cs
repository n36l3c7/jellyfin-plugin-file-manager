using System;
using System.IO;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Creates symbolic links, skipping the calling test where the platform forbids it.
/// </summary>
internal static class Links
{
    public static void Directory(string path, string target)
    {
        Create(() => System.IO.Directory.CreateSymbolicLink(path, target));
    }

    public static void File(string path, string target)
    {
        Create(() => System.IO.File.CreateSymbolicLink(path, target));
    }

    private static void Create(Func<FileSystemInfo> create)
    {
        try
        {
            create();
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating symbolic links is not permitted on this Windows machine: " + ex.Message);
        }
    }
}
