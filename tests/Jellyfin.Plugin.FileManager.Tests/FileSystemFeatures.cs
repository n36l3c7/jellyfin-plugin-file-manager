using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Finds out, once, what the file system of the temporary folder can do. Network
/// and removable file systems lack features some tests are about.
/// </summary>
internal static class FileSystemFeatures
{
    private static readonly Lazy<bool> KeepsModes = new(() => Try(folder =>
    {
        var path = folder.CreateFile("file");
        Permissions.Set(path, UnixFileMode.UserRead | UnixFileMode.GroupExecute);
        return Permissions.Get(path) == (UnixFileMode.UserRead | UnixFileMode.GroupExecute);
    }));

    private static readonly Lazy<bool> KeepsOwners = new(() => Try(folder =>
    {
        var path = folder.CreateFile("file");
        using var change = Process.Start("chown", ["1234:2345", path]);
        change.WaitForExit();
        using var read = Process.Start(new ProcessStartInfo("stat", ["-c", "%u:%g", path]) { RedirectStandardOutput = true })!;
        return read.StandardOutput.ReadToEnd().Trim() == "1234:2345";
    }));

    private static readonly Lazy<bool> HasLinks = new(() => Try(folder =>
    {
        // SMB servers often accept some of these and refuse the others.
        var targets = new[] { folder.CreateFile("sub/file"), Path.Combine("sub", "file"), "sub", "missing" };
        return targets.Select((target, i) => Directory.CreateSymbolicLink(folder.Combine("link" + i), target).LinkTarget).SequenceEqual(targets);
    }));

    private static readonly Lazy<bool> HasBackslashNames = new(() => Try(folder =>
    {
        File.WriteAllText(folder.Combine("a\\b"), string.Empty);
        return Path.GetFileName(Directory.GetFiles(folder.Path).Single()) == "a\\b";
    }));

    private static readonly Lazy<bool> MovesFoldersInUse = new(() => Try(folder =>
    {
        using var file = new FileStream(folder.CreateFile("dir/file"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Directory.Move(folder.Combine("dir"), folder.Combine("moved"));
        return true;
    }));

    private static readonly Lazy<bool> DeletesFoldersInUse = new(() => Try(folder =>
    {
        using var file = new FileStream(folder.CreateFile("dir/file"), FileMode.Open, FileAccess.Write, FileShare.None);
        Directory.Delete(folder.Combine("dir"), recursive: true);
        return true;
    }));

    /// <summary>
    /// Gets a value indicating whether symbolic links with any target can be created.
    /// </summary>
    public static bool SupportsLinks => HasLinks.Value;

    public static void RequireUnixModes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix only.");
        Assert.SkipUnless(KeepsModes.Value, "The file system does not keep Unix permissions.");
    }

    public static void RequireUnixOwners()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.IsPrivilegedProcess, "Needs root on Linux.");
        Assert.SkipUnless(KeepsOwners.Value, "The file system does not keep Unix owners.");
    }

    public static void RequireBackslashNames()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such names.");
        Assert.SkipUnless(HasBackslashNames.Value, "The file system does not allow a backslash in names.");
    }

    public static void RequireMovingFoldersInUse()
    {
        Assert.SkipUnless(MovesFoldersInUse.Value, "The file system refuses to move a folder with open files.");
    }

    public static void RequireDeletingFoldersInUse()
    {
        Assert.SkipUnless(DeletesFoldersInUse.Value, "The file system refuses to delete a folder with open files.");
    }

    private static bool Try(Func<TempDirectory, bool> probe)
    {
        var folder = new TempDirectory();
        try
        {
            return probe(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            folder.Dispose();
        }
    }
}
