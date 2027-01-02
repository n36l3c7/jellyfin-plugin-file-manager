using System;
using System.IO;
using System.Linq;
using System.Threading;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class SearchServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeClock _clock = new();
    private readonly FakeRootProvider _provider = new();
    private readonly SearchService _service;

    public SearchServiceTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "a", Path = _temp.CreateDirectory("a") });
        _service = new SearchService(_provider, _clock);
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public void Search_FindsFilesAndFoldersAtEveryLevel()
    {
        _temp.CreateFile("a/Movie.mkv", "12345");
        _temp.CreateFile("a/x/y/old MOVIES/other.txt");
        _temp.CreateFile("a/x/movie.srt");

        var result = Search(" movie ");

        Assert.Equal(("a", string.Empty, "movie", false), (result.RootId, result.Path, result.Query, result.Truncated));
        Assert.Equal(["Movie.mkv", "x/movie.srt", "x/y/old MOVIES"], result.Entries.Select(entry => entry.Path));
        Assert.Equal((5L, false), (result.Entries[0].Size, result.Entries[0].IsDirectory));
        Assert.True(result.Entries[2].IsDirectory);
    }

    [Fact]
    public void Search_StaysBelowTheFolder()
    {
        _temp.CreateFile("a/hit");
        _temp.CreateFile("a/x/hit");

        var result = Search("hit", "x");

        Assert.Equal("x", result.Path);
        Assert.Equal("x/hit", Assert.Single(result.Entries).Path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Search_EmptyQuery_Throws(string? query)
    {
        Assert.Equal(FileManagerError.InvalidName, Assert.Throws<FileManagerException>(() => Search(query)).Error);
    }

    [Fact]
    public void Search_QueryLength_IsLimited()
    {
        Assert.Empty(Search(new string('x', 255)).Entries);
        Assert.Equal(FileManagerError.InvalidName, Assert.Throws<FileManagerException>(() => Search(new string('x', 256))).Error);
    }

    [Theory]
    [InlineData("file", FileManagerError.NotADirectory)]
    [InlineData("gone", FileManagerError.NotFound)]
    [InlineData("..", FileManagerError.InvalidPath)]
    [InlineData(".trash", FileManagerError.InvalidPath)]
    public void Search_InvalidFolder_Throws(string path, FileManagerError expected)
    {
        _temp.CreateFile("a/file");

        Assert.Equal(expected, Assert.Throws<FileManagerException>(() => Search("x", path)).Error);
    }

    [Theory]
    [InlineData(-5, 1, true)]
    [InlineData(0, 1, true)]
    [InlineData(2, 2, true)]
    [InlineData(3, 3, false)]
    public void Search_Limit_TruncatesOnlyIfThereIsMore(int limit, int expected, bool truncated)
    {
        _temp.CreateFile("a/hit1");
        _temp.CreateFile("a/hit2");
        _temp.CreateFile("a/x/hit3");

        var result = Search("hit", limit: limit);

        Assert.Equal((expected, truncated), (result.Entries.Count, result.Truncated));
    }

    [Fact]
    public void Search_Limit_IsCapped()
    {
        for (var i = 0; i <= SearchService.MaxLimit; i++)
        {
            _temp.CreateFile($"a/hit{i}");
        }

        var result = Search("hit", limit: int.MaxValue);

        Assert.Equal((SearchService.MaxLimit, true), (result.Entries.Count, result.Truncated));
    }

    [Theory]
    [InlineData(".trash")]
    [InlineData(".TRASH")]
    public void Search_NeverShowsTheTrash(string name)
    {
        _temp.CreateFile($"a/{name}/trash item");
        _temp.CreateFile("a/x/.trash/trash item");

        _temp.CreateFile("a/x/trash can");

        Assert.Equal(["x/trash can"], Search("trash").Entries.Select(entry => entry.Path));
    }

    [Fact]
    public void Search_ListsLinksWithoutFollowingThem()
    {
        _temp.CreateFile("outside/hit secret");
        _temp.CreateFile("a/x/hit");
        Links.Directory(_temp.Combine("a", "hit link"), _temp.Combine("outside"));
        Links.Directory(_temp.Combine("a", "x", "loop"), _temp.Combine("a"));

        var result = Search("hit");

        Assert.Equal(["hit link", "x/hit"], result.Entries.Select(entry => entry.Path));
        Assert.Equal((true, false), (result.Entries[0].IsLink, result.Entries[0].IsDirectory));
    }

    [Fact]
    public void Search_SkipsUnreadableFolders()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs an unprivileged Unix user.");
        _temp.CreateFile("a/locked/hit");
        _temp.CreateFile("a/open/hit");
        var locked = _temp.Combine("a", "locked");
        Permissions.Set(locked, UnixFileMode.None);
        try
        {
            var result = Search("hit");

            Assert.Equal("open/hit", Assert.Single(result.Entries).Path);
            Assert.False(result.Truncated);
            Assert.Equal(FileManagerError.AccessDenied, Assert.Throws<FileManagerException>(() => Search("hit", "locked")).Error);
        }
        finally
        {
            Permissions.Set(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Search_StopsAfterTheTimeBudget()
    {
        for (var i = 0; i < 20; i++)
        {
            _temp.CreateFile($"a/hit{i}");
        }

        _clock.Step = TimeSpan.FromSeconds(4);
        var result = Search("hit");

        Assert.True(result.Truncated);
        Assert.Equal(2, result.Entries.Count);
    }

    [Fact]
    public void Search_EmptyFolders_CountTowardsTheTimeBudget()
    {
        for (var i = 0; i < 10; i++)
        {
            _temp.CreateDirectory("a", $"dir{i}");
        }

        // Listing the root takes 11 of these steps, which is within the budget.
        _clock.Step = TimeSpan.FromSeconds(1.2);

        Assert.True(Search("hit").Truncated);
    }

    [Fact]
    public void Search_PendingFolders_AreLimited()
    {
        _temp.CreateFile("a/x/hit");
        _temp.CreateFile("a/y/hit");
        var limit = new DirectoryInfo(_temp.Combine("a", "x")).FullName.Length;

        // Only one of the folders fits. Once searched it makes room again.
        Assert.Equal((1, true), SearchWithLimit(limit));
        Assert.Equal((2, false), SearchWithLimit(limit * 2));

        Directory.Delete(_temp.Combine("a", "y"), recursive: true);
        _temp.CreateFile("a/x/y/hit");
        Assert.Equal((2, false), SearchWithLimit(limit + 2));

        (int Count, bool Truncated) SearchWithLimit(int characters)
        {
            var service = new SearchService(_provider, _clock) { PendingCharacterLimit = characters };
            var result = service.Search("a", null, "hit", 10, TestContext.Current.CancellationToken);
            return (result.Entries.Count, result.Truncated);
        }
    }

    [Fact]
    public void Search_StopsAtTheDepthLimit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Deep folder trees are too slow on Windows.");
        var deepest = string.Join('/', Enumerable.Repeat("d", EntryOperations.MaxDepth - 1));
        _temp.CreateFile($"a/{deepest}/hit");
        Assert.Equal((1, false), (Search("hit").Entries.Count, Search("hit").Truncated));

        _temp.CreateFile($"a/{deepest}/d/hit");
        Assert.Equal((1, true), (Search("hit").Entries.Count, Search("hit").Truncated));
    }

    [Fact]
    public void Search_CanBeCancelled()
    {
        _temp.CreateFile("a/x");
        using var source = new CancellationTokenSource();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(() => _service.Search("a", null, "x", 10, source.Token));

        File.Delete(_temp.Combine("a", "x"));
        Assert.Throws<OperationCanceledException>(() => _service.Search("a", null, "x", 10, source.Token));
    }

    private SearchResult Search(string? query, string? path = null, int limit = 200)
    {
        return _service.Search("a", path, query, limit, TestContext.Current.CancellationToken);
    }
}
