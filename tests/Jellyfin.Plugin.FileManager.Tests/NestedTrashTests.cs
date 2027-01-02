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
/// A root that contains another one, whose trash is then below the top of the outer root.
/// </summary>
public sealed class NestedTrashTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly TrashService _trash;
    private readonly string _itemPath;

    public NestedTrashTests()
    {
        _temp.CreateFile("outer/lib/inner/deleted", "secret");
        _temp.CreateFile("outer/lib/inner/kept", "x");
        _temp.CreateDirectory("other");
        _provider.Roots.Add(new RootFolder { Id = "outer", Path = _temp.Combine("outer") });
        _provider.Roots.Add(new RootFolder { Id = "inner", Path = _temp.Combine("outer", "lib", "inner") });
        _provider.Roots.Add(new RootFolder { Id = "other", Path = _temp.Combine("other") });
        _trash = new TrashService(_provider, new FakeClock(), NullLogger<TrashService>.Instance);
        _itemPath = "lib/inner/.trash/" + _trash.MoveToTrash("inner", "deleted").Id;
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public async Task InnerTrash_IsInvisibleFromTheOuterRoot()
    {
        var browser = new FileBrowserService(_provider);
        var archives = new ArchiveDownloadService(_provider, NullLogger<ArchiveDownloadService>.Instance);

        Assert.Equal("kept", Assert.Single(browser.List("outer", "lib/inner").Entries).Name);
        Assert.Empty(new SearchService(_provider, TimeProvider.System).Search("outer", null, "content", 10, Token).Entries);
        Assert.Empty(new SearchService(_provider, TimeProvider.System).Search("outer", null, "trash", 10, Token).Entries);

        var (source, name) = archives.Resolve("outer", "lib");
        using var output = new MemoryStream();
        await archives.WriteAsync(source, name, output, Token);
        using var archive = new ZipArchive(output);
        Assert.Equal(["lib/", "lib/inner/", "lib/inner/kept"], archive.Entries.Select(entry => entry.FullName));
    }

    [Fact]
    public void InnerTrash_CannotBeAddressedFromTheOuterRoot()
    {
        var browser = new FileBrowserService(_provider);
        var operations = Operations(EntryMover.Move);

        AssertError(FileManagerError.InvalidPath, () => browser.List("outer", "lib/inner/.trash"));
        AssertError(FileManagerError.InvalidPath, () => browser.ResolveFile("outer", _itemPath + "/content"));
        AssertError(FileManagerError.InvalidPath, () => browser.ResolveFile("outer", _itemPath.Replace(".trash", ".TRASH", StringComparison.Ordinal) + "/content"));
        AssertError(FileManagerError.InvalidPath, () => operations.Delete("outer", "lib/inner/.trash", permanent: true));
        AssertError(FileManagerError.InvalidPath, () => operations.Rename("outer", _itemPath + "/content", "x"));
        AssertError(FileManagerError.InvalidName, () => operations.Rename("outer", "lib/inner/kept", ".Trash"));
        AssertError(FileManagerError.InvalidName, () => operations.CreateFolder("outer", "lib", ".trash"));
        Assert.Single(_trash.List("inner"));
    }

    [Fact]
    public async Task OuterFolder_IsCopiedWithoutTheTrashButNotMovedAcrossFileSystems()
    {
        var operations = Operations((_, _) => MoveOutcome.DifferentFileSystem);

        await operations.CopyAsync("outer", "lib", "other", null, false, Token);
        Assert.Equal(["kept"], Directory.EnumerateFiles(_temp.Combine("other"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.Empty(Directory.EnumerateDirectories(_temp.Combine("other"), ".trash", SearchOption.AllDirectories));

        var exception = await Assert.ThrowsAsync<FileManagerException>(
            () => operations.MoveAsync("outer", "lib", "other", null, true, Token));
        Assert.Equal(FileManagerError.InvalidPath, exception.Error);
        Assert.Single(_trash.List("inner"));
        Assert.Single(Directory.EnumerateFileSystemEntries(_temp.Combine("other")));
    }

    [Fact]
    public async Task Extract_RefusesTheTrashName()
    {
        using (var archive = ZipFile.Open(_temp.Combine("other", "x.zip"), ZipArchiveMode.Create))
        {
            archive.CreateEntry("dir/.Trash/file");
        }

        var exception = await Assert.ThrowsAsync<FileManagerException>(
            () => new ArchiveExtractionService(_provider, new FakeSettings()).ExtractAsync("other", "x.zip", "other", null, false, Token));
        Assert.Equal(FileManagerError.InvalidPath, exception.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/item")]
    public void RootInTheTrashOfAnotherRoot_IsUnavailable(string below)
    {
        var item = _itemPath["lib/inner/.trash/".Length..];
        _provider.Roots.Add(new RootFolder { Id = "bad", Path = _temp.Combine("outer", "lib", "inner", ".trash") + below.Replace("item", item, StringComparison.Ordinal) });

        AssertUnavailable("bad");
    }

    [Fact]
    public void RootLinkedIntoTheTrashOfAnotherRoot_IsUnavailable()
    {
        Links.Directory(_temp.Combine("link"), _temp.Combine("outer", "lib", "inner", ".trash"));
        _provider.Roots.Add(new RootFolder { Id = "bad", Path = _temp.Combine("link") });

        AssertUnavailable("bad");
    }

    [Fact]
    public void RootBelowAFolderThatIsOnlyNamedLikeTheTrash_Works()
    {
        _temp.CreateFile("free/.trash/root/file");
        _provider.Roots.Add(new RootFolder { Id = "free", Path = _temp.Combine("free", ".trash", "root") });
        _provider.Roots.Add(new RootFolder { Id = "gone", Path = _temp.Combine("gone") });

        Assert.Equal("file", Assert.Single(new FileBrowserService(_provider).List("free", null).Entries).Name);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void AssertError(FileManagerError expected, Action action)
    {
        Assert.Equal(expected, Assert.Throws<FileManagerException>(action).Error);
    }

    private void AssertUnavailable(string rootId)
    {
        var browser = new FileBrowserService(_provider);

        AssertError(FileManagerError.RootUnavailable, () => browser.List(rootId, null));
        AssertError(FileManagerError.RootUnavailable, () => _trash.List(rootId));
        Assert.Equal(
            ["outer", "inner", "other"],
            browser.GetRoots().Where(root => root.Available).Select(root => root.Id));
        Assert.Equal(0, _trash.PurgeExpired(TimeSpan.FromDays(1), DateTimeOffset.UnixEpoch));
    }

    private FileOperationsService Operations(Func<string, string, MoveOutcome> mover)
    {
        return new FileOperationsService(_provider, new FakeSettings(), _trash) { Mover = mover };
    }
}
