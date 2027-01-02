using System;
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
/// Another program deletes or moves folders a running operation works with. An
/// original may only disappear if its copy is complete.
/// </summary>
public sealed class ConcurrentChangeTests : IDisposable
{
    private const string Staging = "temp";

    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly FakeSettings _settings = new();

    public ConcurrentChangeTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "a", Path = _temp.CreateDirectory("a") });
        _provider.Roots.Add(new RootFolder { Id = "b", Path = _temp.CreateDirectory("b") });
        _temp.CreateDirectory("b", "out");

        // One file per folder, so that whatever is copied last needs a folder of its own.
        foreach (var name in new[] { "1", "2", "3" })
        {
            _temp.CreateFile($"a/dir/{name}/file", "content " + name);
        }
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Theory]
    [InlineData(true, "out")]
    [InlineData(true, "out/" + Staging)]
    [InlineData(false, "out")]
    [InlineData(false, "out/" + Staging)]
    public async Task DestinationDeleted_FailsAndKeepsTheOriginals(bool move, string deleted)
    {
        FileSystemFeatures.RequireDeletingFoldersInUse();

        await AssertFailsAsync(move, 1, () => Directory.Delete(InB(deleted), recursive: true));

        Assert.Empty(Directory.EnumerateFiles(_temp.Combine("b"), "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(true, "out")]
    [InlineData(true, "out/" + Staging)]
    [InlineData(false, "out")]
    [InlineData(false, "out/" + Staging)]
    public async Task DestinationRenamed_FailsAndKeepsTheOriginals(bool move, string renamed)
    {
        FileSystemFeatures.RequireMovingFoldersInUse();

        await AssertFailsAsync(move, 1, () => Directory.Move(InB(renamed), InB("away")));

        Assert.False(Directory.Exists(InB(renamed)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinishedSubfolderDeleted_FailsAndCleansUp(bool move)
    {
        // At the last file, the other folders are finished.
        await AssertFailsAsync(move, 3, () => Directory.Delete(FinishedFolder(), recursive: true));

        Assert.Empty(Directory.EnumerateFileSystemEntries(InB("out")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinishedFileTruncated_FailsAndCleansUp(bool move)
    {
        await AssertFailsAsync(move, 3, () => File.WriteAllText(Path.Combine(FinishedFolder(), "file"), "x"));

        Assert.Empty(Directory.EnumerateFileSystemEntries(InB("out")));
    }

    [Theory]
    [InlineData("out/dir")]
    [InlineData("out/dir/2")]
    [InlineData("out/dir/2/file")]
    public async Task Move_PublishedCopyDeleted_KeepsThoseOriginals(string deleted)
    {
        var service = Service(
            _ => { },
            _ =>
            {
                if (File.Exists(InB(deleted)))
                {
                    File.Delete(InB(deleted));
                }
                else
                {
                    Directory.Delete(InB(deleted), recursive: true);
                }
            });

        var exception = await Assert.ThrowsAsync<FileManagerException>(
            () => service.MoveAsync("a", "dir", "b", "out", false, Token));

        Assert.Equal(FileManagerError.IoError, exception.Error);
        Assert.Contains("could not be removed completely", exception.Message, StringComparison.Ordinal);
        AssertNothingLost();
        Assert.Equal(deleted != "out/dir", !File.Exists(_temp.Combine("a", "dir", "1", "file")));
    }

    [Fact]
    public async Task Move_PublishedFolderReplacedByLink_KeepsTheOriginals()
    {
        var service = Service(
            _ => { },
            final =>
            {
                Directory.Move(final.FullPath, InB("away"));
                Links.Directory(final.FullPath, InB("away"));
            });

        await Assert.ThrowsAsync<FileManagerException>(() => service.MoveAsync("a", "dir", "b", "out", false, Token));

        AssertAllOriginals();
    }

    [Fact]
    public async Task Move_Undisturbed_LeavesNoOriginal()
    {
        await Service(_ => { }).MoveAsync("a", "dir", "b", "out", false, Token);

        Assert.False(Directory.Exists(_temp.Combine("a", "dir")));
        Assert.Equal(3, Directory.EnumerateFiles(InB("out/dir"), "*", SearchOption.AllDirectories).Count());
    }

    [Theory]
    [InlineData("out", 1)]
    [InlineData("out/" + Staging, 1)]
    [InlineData("out/" + Staging + "/1", 1)]
    [InlineData("out/" + Staging + "/1", 3)]
    [InlineData("out/" + Staging + "/1/file", 3)]
    public async Task Extract_FoldersDeletedMeanwhile_FailsWithoutAPartialResult(string deleted, int when)
    {
        using (var archive = ZipFile.Open(_temp.Combine("a", "dir.zip"), ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "1", "2", "3" })
            {
                using var entry = new StreamWriter(archive.CreateEntry(name + "/file").Open());
                entry.Write(name);
            }
        }

        var calls = 0;
        var service = new ArchiveExtractionService(_provider, _settings)
        {
            TemporaryNamer = _ => Staging,
            FileExtracted = _ =>
            {
                if (++calls == when)
                {
                    if (File.Exists(InB(deleted)))
                    {
                        File.Delete(InB(deleted));
                    }
                    else
                    {
                        Directory.Delete(InB(deleted), recursive: true);
                    }
                }
            },
        };

        var exception = await Assert.ThrowsAsync<FileManagerException>(
            () => service.ExtractAsync("a", "dir.zip", "b", "out", false, Token));

        Assert.Contains(exception.Error, new[] { FileManagerError.IoError, FileManagerError.NotFound });
        Assert.Empty(Directory.EnumerateFiles(_temp.Combine("b"), "*", SearchOption.AllDirectories));
        Assert.Equal(deleted != "out", Directory.Exists(InB("out")));
    }

    [Fact]
    public async Task Extract_ReleasesTheArchive()
    {
        ZipFile.Open(_temp.Combine("a", "dir.zip"), ZipArchiveMode.Create).Dispose();

        await new ArchiveExtractionService(_provider, _settings).ExtractAsync("a", "dir.zip", "b", null, false, Token);

        // Fails as long as the archive is open, on Windows and on Linux alike.
        using var exclusive = new FileStream(_temp.Combine("a", "dir.zip"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The rest needs Linux.");
        Assert.DoesNotContain(
            _temp.Combine("a", "dir.zip"),
            Directory.EnumerateFileSystemEntries("/proc/self/fd")
                .Where(path => !path.EndsWith("/" + exclusive.SafeFileHandle.DangerousGetHandle(), StringComparison.Ordinal))
                .Select(path => new FileInfo(path).LinkTarget));
    }

    [Fact]
    public void NewFolder_NeverCreatesParentsNorAcceptsExistingEntries()
    {
        _temp.CreateFile("b/file");

        foreach (var isPrivate in new[] { true, false })
        {
            Assert.Throws<FileNotFoundException>(() => NewFolder.Create(InB("missing/new"), isPrivate));
            Assert.False(Directory.Exists(InB("missing")));
            foreach (var taken in new[] { "out", "file" })
            {
                var exception = Assert.Throws<FileManagerException>(() => NewFolder.Create(InB(taken), isPrivate));
                Assert.Equal(FileManagerError.AlreadyExists, exception.Error);
            }
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FileOperationsService Service(Action<ResolvedPath> copied, Action<ResolvedPath>? published = null)
    {
        var trash = new TrashService(_provider, new FakeClock(), NullLogger<TrashService>.Instance);
        return new FileOperationsService(_provider, _settings, trash)
        {
            Mover = (_, _) => MoveOutcome.DifferentFileSystem,
            TemporaryNamer = _ => Staging,
            ContentsCopied = copied,
            Published = published,
        };
    }

    private async Task AssertFailsAsync(bool move, int when, Action interfere)
    {
        var calls = 0;
        var service = Service(_ =>
        {
            if (++calls == when)
            {
                interfere();
            }
        });

        var exception = await Assert.ThrowsAsync<FileManagerException>(() => move
            ? service.MoveAsync("a", "dir", "b", "out", false, Token)
            : service.CopyAsync("a", "dir", "b", "out", false, Token));

        Assert.Contains(exception.Error, new[] { FileManagerError.IoError, FileManagerError.NotFound });
        Assert.False(Directory.Exists(InB("out/dir")));
        AssertAllOriginals();
    }

    private void AssertAllOriginals()
    {
        foreach (var name in new[] { "1", "2", "3" })
        {
            Assert.Equal("content " + name, File.ReadAllText(_temp.Combine("a", "dir", name, "file")));
        }
    }

    private void AssertNothingLost()
    {
        foreach (var name in new[] { "1", "2", "3" })
        {
            var original = _temp.Combine("a", "dir", name, "file");
            Assert.Equal("content " + name, File.ReadAllText(File.Exists(original) ? original : InB($"out/dir/{name}/file")));
        }
    }

    // Any but the one that was created last, which still holds an open file.
    private string FinishedFolder()
    {
        return Directory.GetDirectories(InB("out/" + Staging)).OrderBy(Directory.GetCreationTimeUtc).First(
            folder => !IsInUse(Path.Combine(folder, "file")));
    }

    private static bool IsInUse(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private string InB(string relativePath)
    {
        return _temp.Combine(["b", .. relativePath.Split('/')]);
    }
}
