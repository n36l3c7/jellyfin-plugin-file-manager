using System;
using System.Diagnostics;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Creates named pipes, skipping the calling test outside Linux.
/// </summary>
internal static class NamedPipes
{
    /// <summary>
    /// How long an operation may take before it counts as blocked.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static void Create(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        using var process = Process.Start("mkfifo", [path]);
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
