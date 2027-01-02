using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class FileAccessRightsTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Theory]
    [InlineData("664", true, false, "664")]
    [InlineData("640", true, false, "640")]
    [InlineData("664", false, false, "604")]
    [InlineData("640", false, false, "600")]
    [InlineData("604", false, false, "600")]
    [InlineData("647", false, false, "604")]
    [InlineData("755", false, false, "705")]
    [InlineData("664", true, true, "600")]
    [InlineData("755", false, true, "700")]
    public void Restrict_NeverAddsAccess(string original, bool groupRestored, bool hasAccessList, string expected)
    {
        var mode = (UnixFileMode)Convert.ToInt32(original, 8);

        var actual = FileAccessRights.Restrict(mode, groupRestored, hasAccessList);

        Assert.Equal(expected, Convert.ToString((int)actual, 8));
    }

    [Fact]
    public void Save_RestoresForeignOwnerAndGroup()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.IsPrivilegedProcess, "Needs root on Linux.");
        var file = _temp.CreateFile("file", "old");
        Run("chown", "1234:2345", file);
        Run("chmod", "664", file);

        Save();

        Assert.Equal("1234:2345:664", Run("stat", "-c", "%u:%g:%a", file));
    }

    [Fact]
    public void Save_OwnFile_KeepsItsMode()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var file = _temp.CreateFile("file", "old");
        Run("chmod", "664", file);

        Save();

        Assert.Equal("664", Run("stat", "-c", "%a", file));
    }

    [Fact]
    public void Save_FileWithAccessList_KeepsOnlyOwnerAccess()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var file = _temp.CreateFile("file", "old");
        SetAccessList(file, "system.posix_acl_access");

        Save();

        Assert.Equal("600", Run("stat", "-c", "%a", file));
    }

    [Fact]
    public void Save_InFolderWithDefaultAccessList_GrantsNothingThroughIt()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var file = _temp.CreateFile("file", "old");
        Run("chmod", "664", file);
        SetAccessList(_temp.Path, "system.posix_acl_default");

        Save();

        // The group digit is the upper limit of every entry in the inherited list.
        Assert.Equal("604", Run("stat", "-c", "%a", file));
    }

    private static string Run(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }

    // Owner rw, user 1234 rw, group r, mask rw, others r, in the format of the kernel.
    private static void SetAccessList(string path, string attribute)
    {
        const uint NoId = uint.MaxValue;
        using var list = new MemoryStream();
        using var writer = new BinaryWriter(list);
        writer.Write(2u);
        foreach (var (tag, permissions, id) in new (ushort, ushort, uint)[] { (1, 6, NoId), (2, 6, 1234), (4, 4, NoId), (16, 6, NoId), (32, 4, NoId) })
        {
            writer.Write(tag);
            writer.Write(permissions);
            writer.Write(id);
        }

        writer.Flush();
        var bytes = list.ToArray();
        if (SetExtendedAttribute(path, attribute, bytes, (nuint)bytes.Length, 0) != 0)
        {
            Assert.Skip("Access control lists are not available here: " + Marshal.GetLastPInvokeErrorMessage());
        }
    }

    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true, ExactSpelling = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int SetExtendedAttribute(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        byte[] value,
        nuint size,
        int flags);

    private void Save()
    {
        var provider = new FakeRootProvider();
        provider.Roots.Add(new RootFolder { Id = "media", Path = _temp.Path });
        var service = new TextFileService(provider);

        service.Save("media", "file", "new", service.Read("media", "file").Modified);

        Assert.Equal("new", File.ReadAllText(_temp.Combine("file")));
    }
}
