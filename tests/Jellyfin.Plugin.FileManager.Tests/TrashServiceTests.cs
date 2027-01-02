using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.ScheduledTasks;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class TrashServiceTests : IDisposable
{
    private const string FakeId = "0123456789abcdef0123456789abcdef";

    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly FakeClock _clock = new();
    private readonly TrashService _trash;

    public TrashServiceTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "media", Path = _temp.CreateDirectory("root") });
        _trash = new TrashService(_provider, _clock, NullLogger<TrashService>.Instance);
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public void File_RoundTrips()
    {
        _temp.CreateFile("root/dir/file.txt", "hello");

        var item = _trash.MoveToTrash("media", "dir/file.txt");

        Assert.Matches("^[0-9a-f]{32}$", item.Id);
        Assert.Equal(
            ("file.txt", "dir/file.txt", false, 5L, _clock.Now),
            (item.Name, item.OriginalPath, item.IsDirectory, item.Size, item.Deleted));
        Assert.False(File.Exists(InRoot("dir/file.txt")));
        Assert.Equal(item, Assert.Single(_trash.List("media")));

        var entry = _trash.Restore("media", item.Id, keepBoth: false);

        Assert.Equal("dir/file.txt", entry.Path);
        Assert.Equal("hello", File.ReadAllText(InRoot("dir/file.txt")));
        AssertTrashIsEmpty();
    }

    [Fact]
    public void Folder_RoundTrips()
    {
        _temp.CreateFile("root/dir/sub/file", "x");

        var item = _trash.MoveToTrash("media", "dir");
        Assert.True(item.IsDirectory);
        Assert.Null(item.Size);
        _trash.Restore("media", item.Id, keepBoth: false);

        Assert.Equal("x", File.ReadAllText(InRoot("dir/sub/file")));
        AssertTrashIsEmpty();
    }

    [Fact]
    public void Link_RoundTripsAndPurgesWithoutTouchingTheTarget()
    {
        var target = _temp.CreateDirectory("outside");
        _temp.CreateFile("outside/secret", "s");
        Links.Directory(InRoot("link"), target);

        var item = _trash.MoveToTrash("media", "link");
        Assert.False(item.IsDirectory);
        Assert.Null(item.Size);
        Assert.True(_trash.Restore("media", item.Id, keepBoth: false).IsLink);
        Assert.Equal(target, new DirectoryInfo(InRoot("link")).LinkTarget);

        _trash.Purge("media", _trash.MoveToTrash("media", "link").Id);

        Assert.Equal("s", File.ReadAllText(_temp.Combine("outside", "secret")));
        AssertTrashIsEmpty();
    }

    [Fact]
    public void MoveToTrash_AcrossFileSystems_ThrowsAndCleansUp()
    {
        _temp.CreateFile("root/file", "x");
        var trash = new TrashService(_provider, _clock, NullLogger<TrashService>.Instance)
        {
            Mover = (_, _) => MoveOutcome.DifferentFileSystem,
        };

        AssertError(FileManagerError.TrashUnavailable, () => trash.MoveToTrash("media", "file"));

        Assert.True(File.Exists(InRoot("file")));
        AssertTrashIsEmpty();
    }

    [Fact]
    public void List_WithoutTrash_IsEmptyAndCreatesNothing()
    {
        Assert.Empty(_trash.List("media"));
        _trash.Empty("media");
        Assert.False(Directory.Exists(InRoot(".trash")));
    }

    [Fact]
    public void List_ReturnsNewestFirst()
    {
        foreach (var name in new[] { "one", "two", "three" })
        {
            _temp.CreateFile("root/" + name);
            _trash.MoveToTrash("media", name);
            _clock.Now += TimeSpan.FromMinutes(1);
        }

        Assert.Equal(["three", "two", "one"], _trash.List("media").Select(item => item.Name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"Name":null,"OriginalPath":"x","IsDirectory":false,"Deleted":"2027-01-01T00:00:00Z"}""")]
    [InlineData("""{"Name":"x","OriginalPath":"","IsDirectory":false,"Deleted":"2027-01-01T00:00:00Z"}""")]
    public void MalformedMetadata_IsNotListedButCanBePurged(string json)
    {
        _temp.CreateFile($"root/.trash/{FakeId}/content");
        _temp.CreateFile($"root/.trash/{FakeId}/meta.json", json);

        Assert.Empty(_trash.List("media"));
        AssertError(FileManagerError.NotFound, () => _trash.Restore("media", FakeId, keepBoth: false));
        _trash.Purge("media", FakeId);
        AssertTrashIsEmpty();
    }

    [Theory]
    [InlineData(64 * 1024, 1)]
    [InlineData((64 * 1024) + 1, 0)]
    public void Metadata_SizeIsLimited(int size, int expectedItems)
    {
        WriteItem("file");
        File.WriteAllText(InRoot($".trash/{FakeId}/meta.json"), Metadata("file").PadRight(size));

        Assert.Equal(expectedItems, _trash.List("media").Count);
    }

    [Fact]
    public async Task NamedPipeAsMetadata_NeitherBlocksNorHidesOtherItems()
    {
        _temp.CreateFile($"root/.trash/{FakeId}/content");
        NamedPipes.Create(InRoot($".trash/{FakeId}/meta.json"));
        _temp.CreateFile("root/file");
        _trash.MoveToTrash("media", "file");

        var purge = Task.Run(
            () =>
            {
                Assert.Single(_trash.List("media"));
                AssertError(FileManagerError.NotFound, () => _trash.Restore("media", FakeId, keepBoth: false));
                return _trash.PurgeExpired(TimeSpan.Zero, _clock.Now);
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(1, await purge.WaitAsync(NamedPipes.Timeout, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Restore_EntryTakenAwayRightAfter_StillSucceeds()
    {
        _temp.CreateFile("root/dir/file", "12345");
        var id = _trash.MoveToTrash("media", "dir/file").Id;
        var trash = new TrashService(_provider, _clock, NullLogger<TrashService>.Instance)
        {
            Mover = (source, target) =>
            {
                var outcome = EntryMover.Move(source, target);
                File.Delete(target);
                return outcome;
            },
        };

        var entry = trash.Restore("media", id, keepBoth: false);

        Assert.Equal(("file", "dir/file", 5L), (entry.Name, entry.Path, entry.Size));
    }

    [Fact]
    public void ForeignEntries_AreIgnoredAndKept()
    {
        _temp.CreateFile("root/.trash/foreign/content");
        _temp.CreateFile("root/.trash/file");
        WriteItem("file", createContent: false);

        Assert.Empty(_trash.List("media"));
        _trash.Empty("media");

        Assert.True(File.Exists(InRoot(".trash/foreign/content")));
        Assert.True(File.Exists(InRoot(".trash/file")));
        Assert.False(Directory.Exists(InRoot(".trash/" + FakeId)));
    }

    [Theory]
    [InlineData("../outside/file", FileManagerError.InvalidPath)]
    [InlineData("a/../../outside/file", FileManagerError.InvalidPath)]
    [InlineData(".trash/planted", FileManagerError.InvalidPath)]
    [InlineData("/", FileManagerError.InvalidPath)]
    [InlineData("file/child", FileManagerError.NotADirectory)]
    public void Restore_HostileMetadata_Throws(string originalPath, FileManagerError expected)
    {
        _temp.CreateDirectory("outside");
        _temp.CreateFile("root/file");
        WriteItem(originalPath);

        AssertError(expected, () => _trash.Restore("media", FakeId, keepBoth: true));

        Assert.True(File.Exists(InRoot($".trash/{FakeId}/content")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("outside")));
    }

    [Fact]
    public void Restore_ParentReplacedByEscapingLink_Throws()
    {
        _temp.CreateDirectory("outside");
        _temp.CreateFile("root/dir/file");
        var item = _trash.MoveToTrash("media", "dir/file");
        Directory.Delete(InRoot("dir"));
        Links.Directory(InRoot("dir"), _temp.Combine("outside"));

        AssertError(FileManagerError.OutsideRoot, () => _trash.Restore("media", item.Id, keepBoth: false));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Combine("outside")));
        Assert.Single(_trash.List("media"));
    }

    [Fact]
    public void Restore_Conflict_FailsOrKeepsBoth()
    {
        _temp.CreateFile("root/file.txt", "deleted");
        var item = _trash.MoveToTrash("media", "file.txt");
        _temp.CreateFile("root/file.txt", "current");

        AssertError(FileManagerError.AlreadyExists, () => _trash.Restore("media", item.Id, keepBoth: false));
        var entry = _trash.Restore("media", item.Id, keepBoth: true);

        Assert.Equal("file (1).txt", entry.Path);
        Assert.Equal("current", File.ReadAllText(InRoot("file.txt")));
        Assert.Equal("deleted", File.ReadAllText(InRoot("file (1).txt")));
    }

    [Fact]
    public void Restore_RecreatesMissingParents()
    {
        _temp.CreateFile("root/a/b/file", "x");
        var item = _trash.MoveToTrash("media", "a/b/file");
        Directory.Delete(InRoot("a"), recursive: true);

        Assert.Equal("a/b/file", _trash.Restore("media", item.Id, keepBoth: false).Path);
        Assert.Equal("x", File.ReadAllText(InRoot("a/b/file")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef\n")]
    [InlineData("../../../../../../../../../../../")]
    [InlineData("ffffffffffffffffffffffffffffffff")]
    public void BadOrUnknownId_IsNotFound(string id)
    {
        WriteItem("file");

        AssertError(FileManagerError.NotFound, () => _trash.Restore("media", id, keepBoth: false));
        AssertError(FileManagerError.NotFound, () => _trash.Purge("media", id));
        Assert.Single(_trash.List("media"));
    }

    [Fact]
    public void LinkedTrashFolder_IsRefused()
    {
        _temp.CreateFile($"outside/{FakeId}/content");
        _temp.CreateFile($"outside/{FakeId}/meta.json", Metadata("file"));
        _temp.CreateFile("root/file", "x");
        Links.Directory(InRoot(".trash"), _temp.Combine("outside"));

        AssertError(FileManagerError.OutsideRoot, () => _trash.List("media"));
        AssertError(FileManagerError.OutsideRoot, () => _trash.MoveToTrash("media", "file"));
        AssertError(FileManagerError.OutsideRoot, () => _trash.Empty("media"));
        AssertError(FileManagerError.OutsideRoot, () => _trash.Purge("media", FakeId));
        Assert.Equal(0, _trash.PurgeExpired(TimeSpan.Zero, DateTimeOffset.MaxValue));

        Assert.True(File.Exists(_temp.Combine("outside", FakeId, "content")));
        Assert.True(File.Exists(InRoot("file")));
    }

    [Fact]
    public void LinkedItemFolder_IsIgnored()
    {
        _temp.CreateFile("outside/content");
        _temp.CreateFile("outside/meta.json", Metadata("file"));
        _temp.CreateDirectory("root", ".trash");
        Links.Directory(InRoot(".trash/" + FakeId), _temp.Combine("outside"));

        Assert.Empty(_trash.List("media"));
        AssertError(FileManagerError.NotFound, () => _trash.Purge("media", FakeId));
        _trash.Empty("media");
        Assert.True(File.Exists(_temp.Combine("outside", "content")));
    }

    [Fact]
    public void Empty_DeletesEverythingWithoutFollowingLinks()
    {
        _temp.CreateFile("outside/secret");
        _temp.CreateFile("root/dir/file");
        _temp.CreateFile("root/file");
        Links.Directory(InRoot("dir/link"), _temp.Combine("outside"));
        _trash.MoveToTrash("media", "dir");
        _trash.MoveToTrash("media", "file");

        _trash.Empty("media");

        AssertTrashIsEmpty();
        Assert.True(File.Exists(_temp.Combine("outside", "secret")));
    }

    [Fact]
    public void PurgeExpired_DeletesOnlyOldItemsOfAvailableRoots()
    {
        _provider.Roots.Insert(0, new RootFolder { Id = "gone", Path = _temp.Combine("gone") });
        _provider.Roots.Add(new RootFolder { Id = "second", Path = _temp.CreateDirectory("second") });
        _temp.CreateFile("root/old");
        _temp.CreateFile("second/old");
        _temp.CreateFile("root/recent");
        _trash.MoveToTrash("media", "old");
        _trash.MoveToTrash("second", "old");
        _clock.Now += TimeSpan.FromTicks(1);
        _trash.MoveToTrash("media", "recent");

        var now = _clock.Now + TimeSpan.FromDays(30) - TimeSpan.FromTicks(1);

        Assert.Equal(2, _trash.PurgeExpired(TimeSpan.FromDays(30), now));
        Assert.Equal("recent", Assert.Single(_trash.List("media")).Name);
        Assert.Empty(_trash.List("second"));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(30, 0)]
    [InlineData(int.MaxValue, 1)]
    public async Task PurgeTask_AppliesTheConfiguredRetention(int days, int expectedLeft)
    {
        _temp.CreateFile("root/file");
        _trash.MoveToTrash("media", "file");
        _clock.Now += TimeSpan.FromDays(31);
        var task = new TrashPurgeTask(
            _trash,
            new ThumbnailCache(FakePaths.Create(_temp.Combine("cache")), NullLogger<ThumbnailCache>.Instance),
            new FakeSettings { TrashRetentionDays = days },
            _clock,
            NullLogger<TrashPurgeTask>.Instance);

        await task.ExecuteAsync(new Progress<double>(), TestContext.Current.CancellationToken);

        Assert.Equal(expectedLeft, _trash.List("media").Count);
        Assert.Single(task.GetDefaultTriggers());
    }

    private static void AssertError(FileManagerError expected, Action action)
    {
        Assert.Equal(expected, Assert.Throws<FileManagerException>(action).Error);
    }

    private static string Metadata(string originalPath)
    {
        return JsonSerializer.Serialize(new
        {
            Name = "file",
            OriginalPath = originalPath,
            IsDirectory = false,
            Size = 0L,
            Deleted = DateTimeOffset.UnixEpoch,
        });
    }

    private void WriteItem(string originalPath, bool createContent = true)
    {
        _temp.CreateFile($"root/.trash/{FakeId}/meta.json", Metadata(originalPath));
        if (createContent)
        {
            _temp.CreateFile($"root/.trash/{FakeId}/content");
        }
    }

    private string InRoot(string relativePath)
    {
        return _temp.Combine(["root", .. relativePath.Split('/')]);
    }

    private void AssertTrashIsEmpty()
    {
        Assert.Empty(Directory.EnumerateFileSystemEntries(InRoot(".trash")));
    }
}
