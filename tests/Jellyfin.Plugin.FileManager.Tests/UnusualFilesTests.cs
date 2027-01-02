using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Files whose time the runtime library cannot express, and devices.
/// </summary>
public sealed class UnusualFilesTests : IDisposable
{
    private readonly string _folder;
    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly FileOperationsService _operations;

    public UnusualFilesTests()
    {
        // Memory file systems store any time, which many others do not.
        _folder = Directory.Exists("/dev/shm") ? "/dev/shm/fm-tests-" + Guid.NewGuid().ToString("N") : _temp.Combine("times");
        Directory.CreateDirectory(_folder);
        _provider.Roots.Add(new RootFolder { Id = "a", Path = _folder });
        _provider.Roots.Add(new RootFolder { Id = "b", Path = _temp.CreateDirectory("b") });
        _operations = new FileOperationsService(
            _provider, new FakeSettings(), new TrashService(_provider, new FakeClock(), NullLogger<TrashService>.Instance));
    }

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        _temp.Dispose();
    }

    [Theory]
    [InlineData("300000000000")]
    [InlineData("-90000000000")]
    public async Task UnsupportedTime_BreaksNothing(string seconds)
    {
        CreateFileOf(seconds);
        var browser = new FileBrowserService(_provider);

        Assert.Equal(["dir", "file"], browser.List("a", null).Entries.Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.All(browser.List("a", null).Entries, entry => Assert.Equal(DateTime.UnixEpoch, entry.Modified));
        Assert.Equal(3, new SearchService(_provider, TimeProvider.System).Search("a", null, "i", 10, Token).Entries.Count);
        Assert.Equal(5, browser.OpenFile("a", "file").Content.ReadAndClose());
        Assert.Equal("dir/file", _operations.Rename("a", "dir/inner", "file").Path);
        Touch(Path.Combine(_folder, "dir"), seconds);

        var archives = new ArchiveDownloadService(_provider, NullLogger<ArchiveDownloadService>.Instance);
        var (source, name) = archives.Resolve("a", null);
        using var zip = new MemoryStream();
        Assert.Equal(0, await archives.WriteAsync(source, name, zip, Token));
        using var archive = new ZipArchive(zip);
        Assert.Equal(4, archive.Entries.Count);

        Assert.Equal("dir", (await _operations.CopyAsync("a", "dir", "b", null, false, Token)).Entry.Path);
        Assert.Equal("file", (await _operations.MoveAsync("a", "file", "b", null, false, Token)).Entry.Path);
        Assert.Equal("hello", File.ReadAllText(_temp.Combine("b", "file")));
        Assert.False(File.Exists(Path.Combine(_folder, "file")));
    }

    [Theory]
    [InlineData("300000000000")]
    [InlineData("253402300799")]
    public void TextWithAnUnsupportedOrTheLatestTime_CanBeSavedOnce(string seconds)
    {
        CreateFileOf(seconds);
        var text = new TextFileService(_provider);
        var opened = text.Read("a", "file");

        var saved = text.Save("a", "file", "new", opened.Modified);

        Assert.Equal("new", text.Read("a", "file").Content);
        Assert.Equal(
            FileManagerError.Modified,
            Assert.Throws<FileManagerException>(() => text.Save("a", "file", "stale", opened.Modified)).Error);
        text.Save("a", "file", "newer", saved.Modified);
    }

    [Fact]
    public void StrayValues_AreTranslated()
    {
        Assert.Equal(FileManagerError.IoError, FileSystemErrors.Translate(new ArgumentOutOfRangeException())?.Error);
        Assert.Null(FileSystemErrors.Translate(new InvalidOperationException()));
    }

    [Theory]
    [InlineData("zero")]
    [InlineData("null")]
    public async Task Devices_AreNotRegularFiles(string name)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        _provider.Roots.Add(new RootFolder { Id = "dev", Path = "/dev" });
        var browser = new FileBrowserService(_provider);
        var archives = new ArchiveDownloadService(_provider, NullLogger<ArchiveDownloadService>.Instance);
        var (source, entryName) = archives.Resolve("dev", name);

        Assert.Equal(FileManagerError.NotAFile, Assert.Throws<FileManagerException>(() => browser.OpenFile("dev", name)).Error);
        Assert.Equal(FileManagerError.NotAFile, Assert.Throws<FileManagerException>(() => new TextFileService(_provider).Read("dev", name)).Error);
        Assert.Equal(
            FileManagerError.NotAFile,
            (await Assert.ThrowsAsync<FileManagerException>(() => _operations.CopyAsync("dev", name, "b", null, false, Token))).Error);
        Assert.Equal(
            FileManagerError.NotAFile,
            (await Assert.ThrowsAsync<FileManagerException>(() => archives.WriteAsync(source, entryName, Stream.Null, Token))).Error);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("b")));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void Touch(string path, string seconds)
    {
        using var touch = Process.Start("touch", ["-d", "@" + seconds, path]);
        touch.WaitForExit();
        Assert.SkipUnless(touch.ExitCode == 0, "This time cannot be set here.");
        using var stat = Process.Start(new ProcessStartInfo("stat", ["-c", "%Y", path]) { RedirectStandardOutput = true })!;
        Assert.SkipUnless(stat.StandardOutput.ReadToEnd().Trim() == seconds, "The file system cannot store this time.");
    }

    private void CreateFileOf(string seconds)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        Directory.CreateDirectory(Path.Combine(_folder, "dir"));
        foreach (var file in new[] { "file", "dir/inner", "dir" })
        {
            var path = Path.Combine(_folder, file);
            if (file != "dir")
            {
                File.WriteAllText(path, "hello");
            }

            Touch(path, seconds);
        }
    }
}

internal static class StreamExtensions
{
    public static long ReadAndClose(this FileStream stream)
    {
        using (stream)
        {
            return stream.ReadAtLeast(new byte[100], 100, throwOnEndOfStream: false);
        }
    }
}
