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

    /// <summary>
    /// Skips the calling test early, for tests that create links where a skip would go unnoticed.
    /// </summary>
    public static void Require()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || FileSystemFeatures.SupportsLinks, "The file system does not store symbolic links reliably.");
    }

    private static void Create(Func<FileSystemInfo> create)
    {
        // Probed first, so that only the absence of the feature skips a test.
        Require();
        try
        {
            create();
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is (IOException or UnauthorizedAccessException))
        {
            Assert.Skip("Creating symbolic links is not permitted on this Windows machine: " + ex.Message);
        }
    }
}
