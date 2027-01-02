using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class FileOperationsServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly FakeSettings _settings = new();
    private readonly TrashService _trash;
    private readonly FileOperationsService _service;

    public FileOperationsServiceTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "a", Path = _temp.CreateDirectory("a") });
        _provider.Roots.Add(new RootFolder { Id = "b", Path = _temp.CreateDirectory("b") });
        _trash = new TrashService(_provider, new FakeClock(), NullLogger<TrashService>.Instance);
        _service = new FileOperationsService(_provider, _settings, _trash);
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Theory]
    [InlineData(null, "new")]
    [InlineData("dir", "dir/new")]
    public void CreateFolder_ReturnsTheNewFolder(string? parent, string expected)
    {
        _temp.CreateDirectory("a", "dir");

        var entry = _service.CreateFolder("a", parent, "new");

        Assert.Equal(("new", expected, true, false), (entry.Name, entry.Path, entry.IsDirectory, entry.IsLink));
        Assert.True(Directory.Exists(InA(expected)));
    }

    [Theory]
    [InlineData("missing", "new", FileManagerError.NotFound)]
    [InlineData("file", "new", FileManagerError.NotADirectory)]
    [InlineData("", "file", FileManagerError.AlreadyExists)]
    [InlineData("", "dir", FileManagerError.AlreadyExists)]
    [InlineData("", "..", FileManagerError.InvalidName)]
    [InlineData("", ".trash", FileManagerError.InvalidName)]
    [InlineData(".trash", "new", FileManagerError.InvalidPath)]
    public void CreateFolder_Rejected(string parent, string name, FileManagerError expected)
    {
        _temp.CreateFile("a/file");
        _temp.CreateDirectory("a", "dir");

        AssertError(expected, () => _service.CreateFolder("a", parent, name));
    }

    [Fact]
    public void CreateFolder_OverDanglingLink_Throws()
    {
        Links.Directory(InA("link"), InA("gone"));

        AssertError(FileManagerError.AlreadyExists, () => _service.CreateFolder("a", null, "link"));
        Assert.False(Directory.Exists(InA("gone")));
    }

    [Fact]
    public void Rename_File_KeepsContent()
    {
        _temp.CreateFile("a/dir/old.txt", "x");

        var entry = _service.Rename("a", "dir/old.txt", "new.txt");

        Assert.Equal("dir/new.txt", entry.Path);
        Assert.Equal("x", File.ReadAllText(InA("dir/new.txt")));
        Assert.False(File.Exists(InA("dir/old.txt")));
    }

    [Theory]
    [InlineData("file")]
    [InlineData("dir")]
    public void Rename_CaseOnly_Works(string name)
    {
        _temp.CreateFile("a/file", "x");
        _temp.CreateDirectory("a", "dir");
        var upper = name.ToUpperInvariant();

        var entry = _service.Rename("a", name, upper);

        Assert.Equal(upper, entry.Name);
        var names = Directory.EnumerateFileSystemEntries(InA(string.Empty)).Select(Path.GetFileName).ToList();
        Assert.Contains(upper, names);
        Assert.DoesNotContain(name, names);
    }

    [Theory]
    [InlineData("missing", "x", FileManagerError.NotFound)]
    [InlineData("", "x", FileManagerError.InvalidPath)]
    [InlineData("file", "dir", FileManagerError.AlreadyExists)]
    [InlineData("file", "other", FileManagerError.AlreadyExists)]
    [InlineData("dir", "file", FileManagerError.AlreadyExists)]
    [InlineData("file", "a/b", FileManagerError.InvalidName)]
    [InlineData("file", ".trash", FileManagerError.InvalidName)]
    public void Rename_Rejected(string path, string newName, FileManagerError expected)
    {
        _temp.CreateFile("a/file", "file");
        _temp.CreateFile("a/other", "other");
        _temp.CreateDirectory("a", "dir");

        AssertError(expected, () => _service.Rename("a", path, newName));
        Assert.Equal("file", File.ReadAllText(InA("file")));
        Assert.Equal("other", File.ReadAllText(InA("other")));
    }

    [Fact]
    public void Rename_Link_LeavesTheTargetUntouched()
    {
        var target = _temp.CreateFile("outside/secret", "s");
        Links.File(InA("link"), target);

        var entry = _service.Rename("a", "link", "renamed");

        Assert.True(entry.IsLink);
        Assert.Equal(target, new FileInfo(InA("renamed")).LinkTarget);
        Assert.Equal("s", File.ReadAllText(target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_FolderToAnotherRoot(bool separateFileSystems)
    {
        _temp.CreateFile("a/dir/sub/file", "x");
        _temp.CreateDirectory("a", "dir", "empty");
        _temp.CreateDirectory("b", "target");

        var result = await Service(separateFileSystems).MoveAsync("a", "dir", "b", "target", false, Token);

        Assert.Equal("target/dir", result.Entry.Path);
        Assert.Equal(0, result.SkippedLinks);
        Assert.Equal("x", File.ReadAllText(_temp.Combine("b", "target", "dir", "sub", "file")));
        Assert.True(Directory.Exists(_temp.Combine("b", "target", "dir", "empty")));
        Assert.False(Directory.Exists(InA("dir")));
        AssertNoTemporaryFiles();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_File_KeepsModificationTime(bool separateFileSystems)
    {
        var modified = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_temp.CreateFile("a/file", "x"), modified);

        var result = await Service(separateFileSystems).MoveAsync("a", "file", "b", null, false, Token);

        Assert.Equal("file", result.Entry.Path);
        Assert.Equal(modified, result.Entry.Modified);
        Assert.False(File.Exists(InA("file")));
    }

    [Fact]
    public async Task Move_RealSeparateFileSystems_FallsBackToCopy()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Directory.Exists("/dev/shm"), "Needs a second file system.");
        var other = Directory.CreateDirectory("/dev/shm/fm-tests-" + Guid.NewGuid().ToString("N")).FullName;
        try
        {
            _provider.Roots.Add(new RootFolder { Id = "shm", Path = other });
            _temp.CreateFile("a/dir/file", "x");
            Assert.Equal(MoveOutcome.DifferentFileSystem, EntryMover.Move(InA("dir"), Path.Combine(other, "probe")));

            await _service.MoveAsync("a", "dir", "shm", null, false, Token);

            Assert.Equal("x", File.ReadAllText(Path.Combine(other, "dir", "file")));
            Assert.False(Directory.Exists(InA("dir")));
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    }

    [Fact]
    public async Task Move_Link_MovesTheLinkItself()
    {
        var target = _temp.CreateDirectory("outside");
        _temp.CreateFile("outside/file");
        Links.Directory(InA("link"), target);

        var result = await _service.MoveAsync("a", "link", "b", null, false, Token);

        Assert.True(result.Entry.IsLink);
        Assert.Equal(target, new DirectoryInfo(_temp.Combine("b", "link")).LinkTarget);
        Assert.True(File.Exists(_temp.Combine("outside", "file")));
    }

    [Fact]
    public async Task Move_LinkAcrossFileSystems_Throws()
    {
        Links.File(InA("link"), _temp.CreateFile("a/file"));

        await AssertErrorAsync(
            FileManagerError.InvalidPath,
            () => Service(separateFileSystems: true).MoveAsync("a", "link", "b", null, false, Token));
        Assert.NotNull(new FileInfo(InA("link")).LinkTarget);
    }

    [Fact]
    public async Task Move_AcrossFileSystems_RefusesFoldersWithLinks()
    {
        _temp.CreateFile("outside/secret", "s");
        _temp.CreateFile("a/dir/file", "x");
        _temp.CreateDirectory("a", "dir", "sub");
        Links.Directory(InA("dir/sub/link"), _temp.Combine("outside"));

        await AssertErrorAsync(
            FileManagerError.InvalidPath,
            () => Service(separateFileSystems: true).MoveAsync("a", "dir", "b", null, false, Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("b")));
        Assert.Equal("x", File.ReadAllText(InA("dir/file")));
        Assert.NotNull(new DirectoryInfo(InA("dir/sub/link")).LinkTarget);
        Assert.True(File.Exists(_temp.Combine("outside", "secret")));
    }

    [Theory]
    [InlineData("one")]
    [InlineData("two")]
    public async Task Move_AcrossFileSystems_KeepsFilesChangedMeanwhile(string changed)
    {
        // The callback runs after each file, so one of the two is changed right after
        // its own copy and the other one later, before the originals are deleted.
        _temp.CreateFile("a/dir/one", "1");
        _temp.CreateFile("a/dir/two", "2");
        var calls = 0;
        var service = new FileOperationsService(_provider, _settings, _trash)
        {
            Mover = (_, _) => MoveOutcome.DifferentFileSystem,
            ContentsCopied = _ =>
            {
                if (++calls == 2)
                {
                    File.AppendAllText(InA("dir/" + changed), "more");
                    _temp.CreateFile("a/dir/new", "n");
                }
            },
        };

        await AssertErrorAsync(FileManagerError.IoError, () => service.MoveAsync("a", "dir", "b", null, false, Token));

        Assert.Equal(
            new[] { changed, "new" }.Order(StringComparer.Ordinal),
            Directory.EnumerateFileSystemEntries(InA("dir")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.EndsWith("more", File.ReadAllText(InA("dir/" + changed)), StringComparison.Ordinal);
        Assert.Equal("1", File.ReadAllText(_temp.Combine("b", "dir", "one")));
        Assert.Equal("2", File.ReadAllText(_temp.Combine("b", "dir", "two")));
    }

    [Fact]
    public async Task Move_AcrossFileSystems_KeepsFileRewrittenWithSameLength()
    {
        _temp.CreateFile("a/file", "old");
        var service = new FileOperationsService(_provider, _settings, _trash)
        {
            Mover = (_, _) => MoveOutcome.DifferentFileSystem,
            ContentsCopied = source =>
            {
                File.WriteAllText(source.FullPath, "new");
                File.SetLastWriteTimeUtc(source.FullPath, DateTime.UtcNow.AddMinutes(1));
            },
        };

        await AssertErrorAsync(FileManagerError.IoError, () => service.MoveAsync("a", "file", "b", null, false, Token));

        Assert.Equal("new", File.ReadAllText(InA("file")));
        Assert.Equal("old", File.ReadAllText(_temp.Combine("b", "file")));
    }

    [Theory]
    [InlineData("dir/temp")]
    [InlineData("dir/sub/temp")]
    public async Task Copy_MeetingItsOwnTemporaryEntry_Aborts(string planted)
    {
        // Stands for the destination being visible inside the source through another mount.
        _temp.CreateDirectory("a", "dir", "sub");
        _temp.CreateFile("a/" + planted);
        var service = new FileOperationsService(_provider, _settings, _trash) { TemporaryNamer = _ => "temp" };

        await AssertErrorAsync(FileManagerError.InvalidPath, () => service.CopyAsync("a", "dir", "b", null, false, Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("b")));
        Assert.True(File.Exists(InA(planted)));
    }

    [Fact]
    public async Task TemporaryNameTaken_FailsWithoutDeletingTheOtherEntry()
    {
        _temp.CreateFile("b/temp/keep");
        _temp.CreateFile("a/file");
        _temp.CreateDirectory("a", "dir");
        var service = new FileOperationsService(_provider, _settings, _trash) { TemporaryNamer = _ => "temp" };

        await AssertErrorAsync(FileManagerError.AlreadyExists, () => service.CopyAsync("a", "dir", "b", null, false, Token));
        Assert.True(File.Exists(_temp.Combine("b", "temp", "keep")));

        Directory.Delete(_temp.Combine("b", "temp"), recursive: true);
        _temp.CreateFile("b/temp", "keep");
        using var content = new MemoryStream([1]);
        await AssertErrorAsync(FileManagerError.AlreadyExists, () => service.CopyAsync("a", "file", "b", null, false, Token));
        await AssertErrorAsync(
            FileManagerError.AlreadyExists,
            () => service.UploadAsync("b", null, "file", false, content, null, Token));
        Assert.Equal("keep", File.ReadAllText(_temp.Combine("b", "temp")));
    }

    [Fact]
    public async Task TemporaryName_HasALongRandomPart()
    {
        string? seen = null;
        using var content = new CallbackStream(() => seen = Path.GetFileName(Directory.EnumerateFiles(InA(string.Empty)).Single()));

        await _service.UploadAsync("a", null, "file.txt", false, content, null, Token);

        Assert.Matches(@"^\.file\.txt\.[0-9a-f]{32}\.part$", seen);
    }

    [Fact]
    public async Task Copy_NamedPipe_ThrowsWithoutBlocking()
    {
        _temp.CreateFile("a/dir/file");
        NamedPipes.Create(InA("dir/pipe"));

        await AssertErrorAsync(
            FileManagerError.NotAFile,
            () => Task.Run(() => _service.CopyAsync("a", "dir", "b", null, false, Token), Token).WaitAsync(NamedPipes.Timeout, Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("b")));
    }

    [Fact]
    public void RequireDepth_AcceptsUpToTheLimit()
    {
        EntryOperations.RequireDepth(EntryOperations.MaxDepth - 1);

        AssertError(FileManagerError.InvalidPath, () => EntryOperations.RequireDepth(EntryOperations.MaxDepth));
    }

    [Fact]
    public async Task DeepFolders_AreRefusedByRecursiveOperations()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows takes minutes to go through paths this deep.");
        _temp.CreateDirectory(["a", "fits", .. Enumerable.Repeat("d", EntryOperations.MaxDepth - 1)]);
        _temp.CreateDirectory(["a", "deep", .. Enumerable.Repeat("d", EntryOperations.MaxDepth)]);

        _service.Delete("a", "fits", permanent: true);
        await AssertErrorAsync(FileManagerError.InvalidPath, () => _service.CopyAsync("a", "deep", "b", null, false, Token));
        AssertError(FileManagerError.InvalidPath, () => _service.Delete("a", "deep", permanent: true));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("b")));
    }

    [Fact]
    public async Task ResultTakenAwayRightAfter_StillSucceeds()
    {
        _temp.CreateFile("a/file", "12345");
        var service = new FileOperationsService(_provider, _settings, _trash)
        {
            Mover = (source, target) =>
            {
                var outcome = EntryMover.Move(source, target);
                File.Delete(target);
                return outcome;
            },
        };

        var moved = await service.MoveAsync("a", "file", "b", null, false, Token);
        Assert.Equal(("file", false, 5L), (moved.Entry.Path, moved.Entry.IsDirectory, moved.Entry.Size));

        _temp.CreateFile("a/file", "12345");
        var renamed = service.Rename("a", "file", "new");
        Assert.Equal(("new", 5L), (renamed.Path, renamed.Size));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transfer_Conflict_FailsOrKeepsBoth(bool copy)
    {
        _temp.CreateFile("a/file.tar.gz", "new");
        _temp.CreateFile("b/file.tar.gz", "old");
        _temp.CreateFile("b/file.tar (1).gz", "older");

        await AssertErrorAsync(FileManagerError.AlreadyExists, () => Transfer(copy, "a", "file.tar.gz", "b", null, false));
        Assert.Equal("new", File.ReadAllText(InA("file.tar.gz")));
        var result = await Transfer(copy, "a", "file.tar.gz", "b", null, true);

        Assert.Equal("file.tar (2).gz", result.Entry.Name);
        Assert.Equal("old", File.ReadAllText(_temp.Combine("b", "file.tar.gz")));
        Assert.Equal("new", File.ReadAllText(_temp.Combine("b", "file.tar (2).gz")));
        Assert.Equal(copy, File.Exists(InA("file.tar.gz")));
    }

    [Theory]
    [InlineData("v1.2", true, "v1.2 (1)")]
    [InlineData(".hidden", false, ".hidden (1)")]
    [InlineData("name", false, "name (1)")]
    public async Task Copy_KeepBoth_NumbersTheName(string name, bool isDirectory, string expected)
    {
        if (isDirectory)
        {
            _temp.CreateDirectory("a", name);
        }
        else
        {
            _temp.CreateFile("a/" + name);
        }

        Assert.Equal(expected, (await _service.CopyAsync("a", name, "a", null, true, Token)).Entry.Name);
    }

    [Theory]
    [InlineData("dir", false)]
    [InlineData("dir/sub", false)]
    [InlineData("dir", true)]
    [InlineData("dir/sub", true)]
    public async Task Transfer_FolderIntoItself_Throws(string destination, bool copy)
    {
        _temp.CreateDirectory("a", "dir", "sub");

        await AssertErrorAsync(FileManagerError.InvalidPath, () => Transfer(copy, "a", "dir", "a", destination, true));
    }

    [Fact]
    public async Task Copy_IntoItselfThroughLinkOrNestedRoot_Throws()
    {
        _temp.CreateDirectory("a", "dir", "sub");
        _provider.Roots.Add(new RootFolder { Id = "nested", Path = InA("dir/sub") });
        await AssertErrorAsync(FileManagerError.InvalidPath, () => _service.CopyAsync("a", "dir", "nested", null, true, Token));

        Links.Directory(InA("link"), InA("dir/sub"));
        await AssertErrorAsync(FileManagerError.InvalidPath, () => _service.CopyAsync("a", "dir", "a", "link", true, Token));
    }

    [Fact]
    public async Task Copy_IntoSiblingWithSamePrefix_Works()
    {
        _temp.CreateDirectory("a", "dir");
        _temp.CreateDirectory("a", "dir2");

        Assert.Equal("dir2/dir", (await _service.CopyAsync("a", "dir", "a", "dir2", false, Token)).Entry.Path);
    }

    [Theory]
    [InlineData("missing", "", FileManagerError.NotFound)]
    [InlineData("file", "missing", FileManagerError.NotFound)]
    [InlineData("file", "other", FileManagerError.NotADirectory)]
    [InlineData("", "", FileManagerError.InvalidPath)]
    [InlineData("file", ".trash", FileManagerError.InvalidPath)]
    [InlineData("dir/.trash", "", FileManagerError.InvalidPath)]
    public async Task Transfer_Rejected(string path, string destination, FileManagerError expected)
    {
        _temp.CreateFile("a/file");
        _temp.CreateFile("a/dir/.trash");
        _temp.CreateFile("b/other");

        await AssertErrorAsync(expected, () => Transfer(false, "a", path, "b", destination, true));
        await AssertErrorAsync(expected, () => Transfer(true, "a", path, "b", destination, true));
    }

    [Fact]
    public async Task Copy_Folder_SkipsAndCountsLinks()
    {
        _temp.CreateFile("outside/secret", "s");
        _temp.CreateFile("a/dir/sub/file", "x");
        Links.Directory(InA("dir/link"), _temp.Combine("outside"));
        Links.File(InA("dir/sub/link"), InA("dir/sub/file"));

        var result = await _service.CopyAsync("a", "dir", "b", null, false, Token);

        Assert.Equal(2, result.SkippedLinks);
        var copied = Directory.EnumerateFileSystemEntries(_temp.Combine("b", "dir"), "*", SearchOption.AllDirectories);
        Assert.Equal(["file", "sub"], copied.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(Directory.Exists(InA("dir/link")));
    }

    [Fact]
    public async Task Copy_Link_Throws()
    {
        Links.File(InA("link"), _temp.CreateFile("a/file"));

        await AssertErrorAsync(FileManagerError.InvalidPath, () => _service.CopyAsync("a", "link", "b", null, false, Token));
    }

    [Fact]
    public async Task Copy_AppliesUnixPermissionsOnlyWhenComplete()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix only.");
            return;
        }

        FileSystemFeatures.RequireUnixModes();

        const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        const UnixFileMode FolderMode = FileMode | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(_temp.CreateFile("a/dir/sub/file"), FileMode);
        File.SetUnixFileMode(InA("dir/sub"), FolderMode);
        File.SetUnixFileMode(InA("dir"), FolderMode | UnixFileMode.GroupExecute);
        var during = new List<UnixFileMode>();
        var service = new FileOperationsService(_provider, _settings, _trash)
        {
            ContentsCopied = _ => during.AddRange(
                Directory.EnumerateFileSystemEntries(_temp.Combine("b"), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None })
                    .Order(StringComparer.Ordinal)
                    .Select(UnixMode)),
        };

        await service.CopyAsync("a", "dir", "b", null, false, Token);

        Assert.Equal([Private | UnixFileMode.UserExecute, Private | UnixFileMode.UserExecute, Private], during);
        Assert.Equal(FolderMode | UnixFileMode.GroupExecute, File.GetUnixFileMode(_temp.Combine("b", "dir")));
        Assert.Equal(FolderMode, File.GetUnixFileMode(_temp.Combine("b", "dir", "sub")));
        Assert.Equal(FileMode, File.GetUnixFileMode(_temp.Combine("b", "dir", "sub", "file")));
    }

    [Fact]
    public async Task Upload_GetsTheDefaultUnixPermissionsOnlyWhenComplete()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix only.");
            return;
        }

        FileSystemFeatures.RequireUnixModes();

        UnixFileMode? during = null;
        using var content = new CallbackStream(
            () => during = UnixMode(Directory.EnumerateFiles(InA(string.Empty)).Single()));

        await _service.UploadAsync("a", null, "file", false, content, null, Token);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, during);
        Assert.Equal(File.GetUnixFileMode(_temp.CreateFile("reference")), File.GetUnixFileMode(InA("file")));
    }

    [Fact]
    public async Task Copy_Cancelled_LeavesNothingBehind()
    {
        _temp.CreateFile("a/dir/file");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _service.CopyAsync("a", "dir", "b", null, false, new CancellationToken(canceled: true)));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("b")));
    }

    [Fact]
    public async Task Move_AcrossFileSystemsFailing_RemovesThePartialCopyAndKeepsTheSource()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Relies on exclusive file locks.");
        _temp.CreateFile("a/dir/a", "x");
        using var locked = new FileStream(_temp.CreateFile("a/dir/b", "y"), FileMode.Open, FileAccess.Read, FileShare.None);

        await AssertErrorAsync(
            FileManagerError.IoError,
            () => Service(separateFileSystems: true).MoveAsync("a", "dir", "b", null, false, Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("b")));
        Assert.True(File.Exists(InA("dir/a")));
    }

    [Theory]
    [InlineData("file")]
    [InlineData("dir")]
    public void Delete_Permanent_BypassesTheTrash(string path)
    {
        _temp.CreateFile("a/file");
        _temp.CreateFile("a/dir/sub/file");

        _service.Delete("a", path, permanent: true);

        Assert.False(Path.Exists(InA(path)));
        Assert.Empty(_trash.List("a"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmptiedFolder_ThatIsNotEmptyYet_IsTriedAgain(bool goesAway)
    {
        // Stands for a deleted file that a network share still lists.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var leftover = _temp.CreateFile("a/dir/leftover");
        var folder = PathGuard.ResolveEntry(_provider.Roots[0], "dir");

        var delete = Task.Run(() => EntryOperations.DeleteSingle(folder, FileAttributes.Directory), Token);
        await Task.Delay(300, Token);
        if (goesAway)
        {
            File.Delete(leftover);
            await delete;
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => delete);
        }

        Assert.Equal(!goesAway, Directory.Exists(InA("dir")));
    }

    [Fact]
    public void Delete_NotPermanent_UsesTheTrash()
    {
        _temp.CreateFile("a/file");

        _service.Delete("a", "file", permanent: false);

        Assert.False(File.Exists(InA("file")));
        Assert.Equal("file", Assert.Single(_trash.List("a")).OriginalPath);
    }

    [Theory]
    [InlineData("missing", FileManagerError.NotFound)]
    [InlineData("", FileManagerError.InvalidPath)]
    [InlineData(".trash", FileManagerError.InvalidPath)]
    public void Delete_Rejected(string path, FileManagerError expected)
    {
        AssertError(expected, () => _service.Delete("a", path, permanent: true));
        AssertError(expected, () => _service.Delete("a", path, permanent: false));
    }

    [Fact]
    public void Delete_Permanent_NeverFollowsLinks()
    {
        _temp.CreateFile("outside/secret", "s");
        _temp.CreateDirectory("a", "dir");
        Links.Directory(InA("dir/folder-link"), _temp.Combine("outside"));
        Links.File(InA("dir/file-link"), _temp.Combine("outside", "secret"));
        Links.Directory(InA("top-link"), _temp.Combine("outside"));
        Links.File(InA("dangling"), _temp.Combine("gone"));

        _service.Delete("a", "dir", permanent: true);
        _service.Delete("a", "top-link", permanent: true);
        _service.Delete("a", "dangling", permanent: true);

        Assert.Empty(Directory.EnumerateFileSystemEntries(InA(string.Empty)));
        Assert.Equal("s", File.ReadAllText(_temp.Combine("outside", "secret")));
    }

    [Fact]
    public async Task Upload_StoresTheFile()
    {
        _temp.CreateDirectory("a", "dir");

        var entry = await Upload("dir", "file.txt", "hello");

        Assert.Equal(("dir/file.txt", 5L), (entry.Path, entry.Size));
        Assert.Equal("hello", File.ReadAllText(InA("dir/file.txt")));
        AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task Upload_Conflict_FailsOrKeepsBoth()
    {
        _temp.CreateFile("a/file.txt", "old");

        await AssertErrorAsync(FileManagerError.AlreadyExists, () => Upload(null, "file.txt", "new"));
        var entry = await Upload(null, "file.txt", "new", keepBoth: true);

        Assert.Equal("file (1).txt", entry.Name);
        Assert.Equal("old", File.ReadAllText(InA("file.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_NameTakenMeanwhile_NeverOverwrites(bool keepBoth)
    {
        using var content = new CallbackStream(() => _temp.CreateFile("a/file.txt", "other"));

        var upload = () => _service.UploadAsync("a", null, "file.txt", keepBoth, content, null, Token);

        if (keepBoth)
        {
            Assert.Equal("file (1).txt", (await upload()).Name);
        }
        else
        {
            await AssertErrorAsync(FileManagerError.AlreadyExists, upload);
        }

        Assert.Equal("other", File.ReadAllText(InA("file.txt")));
        AssertNoTemporaryFiles();
    }

    [Theory]
    [InlineData(5L)]
    [InlineData(1L)]
    [InlineData(null)]
    public async Task Upload_OverTheLimit_ThrowsAndCleansUp(long? declaredLength)
    {
        _settings.MaxUploadSizeBytes = 4;
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("12345"));

        await AssertErrorAsync(
            FileManagerError.TooLarge,
            () => _service.UploadAsync("a", null, "file", false, content, declaredLength, Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(InA(string.Empty)));
    }

    [Fact]
    public async Task Upload_ExactlyTheLimit_Works()
    {
        _settings.MaxUploadSizeBytes = 5;

        Assert.Equal(5, (await Upload(null, "file", "12345")).Size);
    }

    [Fact]
    public async Task Upload_CancelledMidway_CleansUp()
    {
        using var cancellation = new CancellationTokenSource();
        using var content = new CallbackStream(cancellation.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _service.UploadAsync("a", null, "file", false, content, null, cancellation.Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(InA(string.Empty)));
    }

    [Fact]
    public async Task Upload_FolderReplacedByLinkMidway_WritesNothingOutside()
    {
        _temp.CreateDirectory("a", "dir");
        _temp.CreateDirectory("outside");
        Links.Directory(_temp.Combine("probe"), _temp.Combine("outside"));
        FileSystemFeatures.RequireMovingFoldersInUse();
        using var content = new CallbackStream(() =>
        {
            Directory.Move(InA("dir"), InA("away"));
            Links.Directory(InA("dir"), _temp.Combine("outside"));
        });

        await AssertErrorAsync(
            FileManagerError.OutsideRoot,
            () => _service.UploadAsync("a", "dir", "file", false, content, null, Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("outside")));
    }

    [Theory]
    [InlineData("", "a/b", FileManagerError.InvalidName)]
    [InlineData("", "..", FileManagerError.InvalidName)]
    [InlineData("", ".trash", FileManagerError.InvalidName)]
    [InlineData("missing", "file", FileManagerError.NotFound)]
    [InlineData("../b", "file", FileManagerError.InvalidPath)]
    public async Task Upload_Rejected(string folder, string name, FileManagerError expected)
    {
        await AssertErrorAsync(expected, () => Upload(folder, name, "x"));
    }

    [Fact]
    public async Task Upload_LongestName_Works()
    {
        var name = new string('n', 255);

        Assert.Equal(name, (await Upload(null, name, "x")).Name);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static UnixFileMode UnixMode(string path)
    {
        return OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(path);
    }

    private static void AssertError(FileManagerError expected, Action action)
    {
        Assert.Equal(expected, Assert.Throws<FileManagerException>(action).Error);
    }

    private static async Task AssertErrorAsync(FileManagerError expected, Func<Task> action)
    {
        Assert.Equal(expected, (await Assert.ThrowsAsync<FileManagerException>(action)).Error);
    }

    private FileOperationsService Service(bool separateFileSystems)
    {
        return separateFileSystems
            ? new FileOperationsService(_provider, _settings, _trash) { Mover = (_, _) => MoveOutcome.DifferentFileSystem }
            : _service;
    }

    private Task<TransferResult> Transfer(bool copy, string root, string path, string toRoot, string? toPath, bool keepBoth)
    {
        return copy
            ? _service.CopyAsync(root, path, toRoot, toPath, keepBoth, Token)
            : _service.MoveAsync(root, path, toRoot, toPath, keepBoth, Token);
    }

    private async Task<FileEntry> Upload(string? folder, string name, string text, bool keepBoth = false)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return await _service.UploadAsync("a", folder, name, keepBoth, content, content.Length, Token);
    }

    private string InA(string relativePath)
    {
        return _temp.Combine(["a", .. relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
    }

    private void AssertNoTemporaryFiles()
    {
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Path, "*.part", SearchOption.AllDirectories));
    }

    /// <summary>
    /// Yields one byte, then runs a callback before reporting the end of the stream.
    /// </summary>
    private sealed class CallbackStream(Action callback) : MemoryStream([1])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                callback();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return read;
        }
    }
}
