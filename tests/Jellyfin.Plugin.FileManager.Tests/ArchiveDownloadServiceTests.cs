using System;
using System.Collections.Generic;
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

public sealed class ArchiveDownloadServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly RootFolder _root;
    private readonly FakeRootProvider _provider = new();
    private readonly ArchiveDownloadService _service;

    public ArchiveDownloadServiceTests()
    {
        _root = new RootFolder { Id = "a", Name = "Media", Path = _temp.CreateDirectory("a") };
        _provider.Roots.Add(_root);
        _service = new ArchiveDownloadService(_provider, NullLogger<ArchiveDownloadService>.Instance);
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public async Task Folder_KeepsTreeContentsAndTimes()
    {
        var modified = new DateTime(2020, 5, 6, 7, 8, 10, DateTimeKind.Local);
        File.SetLastWriteTime(_temp.CreateFile("a/x/dir/naïve.txt", "hello"), modified);
        _temp.CreateFile("a/x/empty file");
        _temp.CreateDirectory("a", "x", "empty dir");

        var (archive, skipped) = await WriteAsync("x");
        using (archive)
        {
            Assert.Equal(0, skipped);
            Assert.Equal(
                ["x/", "x/dir/", "x/dir/naïve.txt", "x/empty dir/", "x/empty file"],
                Names(archive));
            var entry = archive.GetEntry("x/dir/naïve.txt")!;
            Assert.Equal("hello", Read(entry));
            Assert.Equal(modified, entry.LastWriteTime.DateTime);
            Assert.Equal(entry.Length, entry.CompressedLength);
        }
    }

    [Fact]
    public async Task File_IsTheOnlyEntry()
    {
        _temp.CreateFile("a/x/film.mkv", "hello");

        var (archive, _) = await WriteAsync("x/film.mkv");
        using (archive)
        {
            Assert.Equal(["film.mkv"], Names(archive));
        }
    }

    [Theory]
    [InlineData("Media", "Media")]
    [InlineData(" My: media/films. ", "My_ media_films")]
    [InlineData("..", "archive")]
    [InlineData("", "archive")]
    public async Task Root_IsNamedAfterItsDisplayNameAndHidesTheTrash(string rootName, string expected)
    {
        _root.Name = rootName;
        _temp.CreateFile("a/.Trash/secret");
        _temp.CreateFile("a/x/.trash/secret");

        var (archive, skipped) = await WriteAsync(null);
        using (archive)
        {
            Assert.Equal(0, skipped);
            Assert.Equal(
                [expected + "/", expected + "/x/"],
                Names(archive));
        }
    }

    [Fact]
    public async Task Links_AreLeftOut()
    {
        _temp.CreateFile("outside/secret");
        _temp.CreateFile("a/x/file");
        Links.Directory(_temp.Combine("a", "x", "dir link"), _temp.Combine("outside"));
        Links.File(_temp.Combine("a", "x", "file link"), _temp.Combine("outside", "secret"));

        var (archive, skipped) = await WriteAsync("x");
        using (archive)
        {
            Assert.Equal(2, skipped);
            Assert.Equal(["x/", "x/file"], Names(archive));
        }
    }

    [Fact]
    public async Task Link_InsideTheRoot_IsNamedAfterTheLink()
    {
        _temp.CreateFile("a/x/file");
        Links.Directory(_temp.Combine("a", "link"), _temp.Combine("a", "x"));

        var (archive, _) = await WriteAsync("link");
        using (archive)
        {
            Assert.Equal(["link/", "link/file"], Names(archive));
        }
    }

    [Fact]
    public async Task SpecialFiles_AreLeftOut()
    {
        _temp.CreateFile("a/x/file");
        NamedPipes.Create(_temp.Combine("a", "x", "pipe"));

        var (archive, skipped) = await WriteAsync("x").WaitAsync(NamedPipes.Timeout, TestContext.Current.CancellationToken);
        using (archive)
        {
            Assert.Equal(1, skipped);
            Assert.Equal(["x/", "x/file"], Names(archive));
        }
    }

    [Fact]
    public async Task UnreadableEntries_AreLeftOut()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs an unprivileged Unix user.");
        _temp.CreateFile("a/x/open");
        Permissions.Set(_temp.CreateFile("a/x/locked"), UnixFileMode.None);

        var (archive, skipped) = await WriteAsync("x");
        using (archive)
        {
            Assert.Equal(1, skipped);
            Assert.Equal(["x/", "x/open"], Names(archive));
        }

        await AssertNothingWrittenAsync("x/locked", FileManagerError.AccessDenied);
    }

    [Fact]
    public async Task Backslashes_CannotSplitAName()
    {
        FileSystemFeatures.RequireBackslashNames();
        _temp.CreateFile("a/x/..\\..\\evil");

        var (archive, _) = await WriteAsync("x");
        using (archive)
        {
            Assert.Equal(["x/", "x/.._.._evil"], Names(archive));
        }
    }

    [Fact]
    public async Task Timestamps_OutsideTheFormat_AreClamped()
    {
        File.SetLastWriteTimeUtc(_temp.CreateFile("a/old"), new DateTime(1971, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var (archive, _) = await WriteAsync("old");
        using (archive)
        {
            Assert.Equal(1980, Assert.Single(archive.Entries).LastWriteTime.Year);
        }
    }

    [Fact]
    public async Task DeepFolders_AreLeftOut()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Deep folder trees are too slow on Windows.");
        _temp.CreateDirectory(["a", .. Enumerable.Repeat("d", EntryOperations.MaxDepth + 1)]);

        var (archive, skipped) = await WriteAsync("d");
        using (archive)
        {
            Assert.Equal((EntryOperations.MaxDepth, 1), (archive.Entries.Count, skipped));
        }
    }

    [Theory]
    [InlineData("gone", FileManagerError.NotFound)]
    [InlineData(".trash", FileManagerError.InvalidPath)]
    [InlineData("../outside", FileManagerError.InvalidPath)]
    public void Resolve_Rejected(string path, FileManagerError expected)
    {
        _temp.CreateFile("a/.trash/x");

        Assert.Equal(expected, Assert.Throws<FileManagerException>(() => _service.Resolve("a", path)).Error);
    }

    [Fact]
    public async Task Source_ReplacedByLink_IsNotFollowed()
    {
        _temp.CreateFile("outside/secret");
        _temp.CreateDirectory("a", "x");
        var (source, name) = _service.Resolve("a", "x");
        Directory.Delete(source.FullPath);
        Links.Directory(source.FullPath, _temp.Combine("outside"));

        using var output = new AsyncOnlyStream();
        await Assert.ThrowsAsync<FileManagerException>(
            () => _service.WriteAsync(source, name, output, TestContext.Current.CancellationToken));
        Assert.Empty(output.ToArray());
    }

    [Fact]
    public async Task Cancellation_LeavesTheArchiveWithoutIndex()
    {
        _temp.CreateFile("a/x/1", "hello");
        _temp.CreateFile("a/x/2", "hello");
        using var cancellation = new CancellationTokenSource();
        using var output = new AsyncOnlyStream { Written = _ => cancellation.CancelAsync() };
        var (source, name) = _service.Resolve("a", "x");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.WriteAsync(source, name, output, cancellation.Token));

        Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(output.ToArray())));
    }

    [Theory]
    [InlineData(4, 100, true)]
    [InlineData(3, 100, false)]
    [InlineData(100, 12, true)]
    [InlineData(100, 11, false)]
    public async Task Limits_StopTheArchiveWithoutIndex(int items, int characters, bool accepted)
    {
        // Names: x, x/1, x/d, x/d/2. The trailing separators do not count.
        _temp.CreateFile("a/x/1", "hello");
        _temp.CreateFile("a/x/d/2", "hello");
        var service = new ArchiveDownloadService(_provider, NullLogger<ArchiveDownloadService>.Instance)
        {
            ItemLimit = items,
            NameCharacterLimit = characters,
        };
        using var output = new AsyncOnlyStream();
        var (source, name) = service.Resolve("a", "x");
        var writing = service.WriteAsync(source, name, output, TestContext.Current.CancellationToken);

        if (accepted)
        {
            await writing;
            using var archive = new ZipArchive(new MemoryStream(output.ToArray()));
            Assert.Equal(4, archive.Entries.Count);
        }
        else
        {
            Assert.Equal(FileManagerError.TooLarge, (await Assert.ThrowsAsync<FileManagerException>(() => writing)).Error);
            Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(output.ToArray())));
        }
    }

    [Theory]
    [InlineData("x", new[] { "x/a.txt", "x/b.txt" }, new[] { "a.txt", "b.txt" })]
    [InlineData("x", new[] { "x/a.txt", "x/d" }, new[] { "a.txt", "d/", "d/c.txt" })]
    [InlineData("x", new[] { "x/a.txt" }, new[] { "a.txt" })]
    [InlineData("x", new[] { "x/d" }, new[] { "d/", "d/c.txt" })]
    [InlineData("Media", new[] { "x/d/c.txt", "y/a.txt" }, new[] { "x/d/c.txt", "y/a.txt" })]
    [InlineData("x", new[] { "x/d/c.txt", "x/a.txt" }, new[] { "a.txt", "d/c.txt" })]
    [InlineData("Media", new[] { "x/d/c.txt", "x", "x/a.txt", "x/", "x/d" }, new[] { "x/", "x/a.txt", "x/b.txt", "x/d/", "x/d/c.txt" })]
    public async Task Selection_IsLaidOutBelowTheCommonFolder(string name, string[] paths, string[] expected)
    {
        _temp.CreateFile("a/x/a.txt");
        _temp.CreateFile("a/x/b.txt");
        _temp.CreateFile("a/x/d/c.txt");
        _temp.CreateFile("a/y/a.txt");

        var selection = _service.ResolveSelection("a", paths);
        var (archive, skipped) = await WriteSelectionAsync(selection);
        using (archive)
        {
            Assert.Equal((name, 0), (selection.Name, skipped));
            Assert.Equal(expected, Names(archive));
        }
    }

    [Fact]
    public async Task Selection_LeavesOutTheTrashAndLinksInsideFolders()
    {
        _temp.CreateFile("outside/secret");
        _temp.CreateFile("a/x/d/file");
        _temp.CreateFile("a/x/d/.trash/secret");
        Links.File(_temp.Combine("a", "x", "d", "link"), _temp.Combine("outside", "secret"));

        var (archive, skipped) = await WriteSelectionAsync(_service.ResolveSelection("a", ["x/d"]));
        using (archive)
        {
            Assert.Equal(1, skipped);
            Assert.Equal(["d/", "d/file"], Names(archive));
        }
    }

    [Theory]
    [InlineData("gone", FileManagerError.NotFound)]
    [InlineData("x/gone", FileManagerError.NotFound)]
    [InlineData("", FileManagerError.InvalidPath)]
    [InlineData("/", FileManagerError.InvalidPath)]
    [InlineData(null, FileManagerError.InvalidPath)]
    [InlineData(".trash/x", FileManagerError.InvalidPath)]
    [InlineData("../outside", FileManagerError.InvalidPath)]
    public void ResolveSelection_RejectsAnyBadPath(string? path, FileManagerError expected)
    {
        _temp.CreateFile("a/x/file");
        _temp.CreateFile("a/.trash/x");

        Assert.Equal(expected, Assert.Throws<FileManagerException>(() => _service.ResolveSelection("a", ["x", path!])).Error);
    }

    [Fact]
    public void ResolveSelection_RejectsPathsThroughALinkThatLeavesTheRoot()
    {
        _temp.CreateFile("outside/secret");
        _temp.CreateFile("a/file");
        Links.Directory(_temp.Combine("a", "link"), _temp.Combine("outside"));

        var exception = Assert.Throws<FileManagerException>(() => _service.ResolveSelection("a", ["file", "link/secret"]));

        Assert.Equal(FileManagerError.OutsideRoot, exception.Error);
    }

    [Theory]
    [InlineData(0, FileManagerError.InvalidPath)]
    [InlineData(1001, FileManagerError.TooLarge)]
    public void ResolveSelection_RejectsTheNumberOfPaths(int count, FileManagerError expected)
    {
        _temp.CreateFile("a/file");

        var paths = Enumerable.Repeat("file", count).ToArray();

        Assert.Equal(expected, Assert.Throws<FileManagerException>(() => _service.ResolveSelection("a", paths)).Error);
    }

    [Fact]
    public void ResolveSelection_AcceptsAThousandPaths()
    {
        _temp.CreateFile("a/file");

        Assert.Single(_service.ResolveSelection("a", Enumerable.Repeat("file", 1000).ToArray()).Items);
    }

    [Fact]
    public async Task ResolveSelection_CanLeaveOutWhatIsGone()
    {
        _temp.CreateFile("a/x/a.txt");

        var selection = _service.ResolveSelection("a", ["x/a.txt", "y/gone"], skipMissing: true);
        var (archive, _) = await WriteSelectionAsync(selection);
        using (archive)
        {
            // Named and laid out as if nothing was gone.
            Assert.Equal("Media", selection.Name);
            Assert.Equal(["x/a.txt"], Names(archive));
        }

        var exception = Assert.Throws<FileManagerException>(() => _service.ResolveSelection("a", ["gone"], skipMissing: true));
        Assert.Equal(FileManagerError.NotFound, exception.Error);
    }

    [Fact]
    public async Task Selection_ItemGoneWhileWriting_IsLeftOut()
    {
        var gone = _temp.CreateFile("a/1");
        _temp.CreateFile("a/2");
        var selection = _service.ResolveSelection("a", ["1", "2"]);
        File.Delete(gone);

        var (archive, skipped) = await WriteSelectionAsync(selection);
        using (archive)
        {
            Assert.Equal(1, skipped);
            Assert.Equal(["2"], Names(archive));
        }
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(2, false)]
    public async Task Selection_SharesTheItemLimit(int items, bool accepted)
    {
        _temp.CreateFile("a/1");
        _temp.CreateFile("a/2");
        _temp.CreateFile("a/3");
        var service = new ArchiveDownloadService(_provider, NullLogger<ArchiveDownloadService>.Instance) { ItemLimit = items };
        using var output = new AsyncOnlyStream();
        var writing = service.WriteAsync(service.ResolveSelection("a", ["1", "2", "3"]), output, TestContext.Current.CancellationToken);

        if (accepted)
        {
            await writing;
        }
        else
        {
            Assert.Equal(FileManagerError.TooLarge, (await Assert.ThrowsAsync<FileManagerException>(() => writing)).Error);
            Assert.Empty(output.ToArray());
        }
    }

    private async Task<(ZipArchive Archive, int Skipped)> WriteSelectionAsync(ArchiveSelection selection)
    {
        using var output = new AsyncOnlyStream();
        var skipped = await _service.WriteAsync(selection, output, TestContext.Current.CancellationToken);
        return (new ZipArchive(new MemoryStream(output.ToArray())), skipped);
    }

    private async Task AssertNothingWrittenAsync(string path, FileManagerError expected)
    {
        using var output = new AsyncOnlyStream();
        var (source, name) = _service.Resolve("a", path);
        var exception = await Assert.ThrowsAsync<FileManagerException>(
            () => _service.WriteAsync(source, name, output, TestContext.Current.CancellationToken));
        Assert.Equal(expected, exception.Error);
        Assert.Empty(output.ToArray());
    }

    private async Task<(ZipArchive Archive, int Skipped)> WriteAsync(string? path)
    {
        using var output = new AsyncOnlyStream();
        var (source, name) = _service.Resolve("a", path);
        var skipped = await _service.WriteAsync(source, name, output, TestContext.Current.CancellationToken);
        return (new ZipArchive(new MemoryStream(output.ToArray())), skipped);
    }

    private static IEnumerable<string> Names(ZipArchive archive)
    {
        return archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal);
    }

    private static string Read(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Behaves like a server response: forward only and without synchronous operations.
    /// </summary>
    private sealed class AsyncOnlyStream : Stream
    {
        private readonly MemoryStream _content = new();

        public Func<long, Task>? Written { get; init; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public byte[] ToArray() => _content.ToArray();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _content.Write(buffer.Span);
            await (Written?.Invoke(_content.Length) ?? Task.CompletedTask);
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Flush() => throw new InvalidOperationException("Synchronous flush.");

        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous write.");

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
