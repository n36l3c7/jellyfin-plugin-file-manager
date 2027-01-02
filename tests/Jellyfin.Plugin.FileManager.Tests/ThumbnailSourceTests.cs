using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Replaces the source of a thumbnail at the worst moments. The encoder opens the
/// path it is given, so it would notice.
/// </summary>
public sealed class ThumbnailSourceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeImageEncoder _encoder = new();

    public ThumbnailSourceTests()
    {
        _temp.CreateFile("a/dir/x.png", "image");
        _temp.CreateFile("outside/x.png", "secret");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Source => _temp.Combine("a", "dir", "x.png");

    private string WorkFolder => _temp.Combine("cache", "filemanager", "thumbnail-work");

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public async Task Encoder_OnlySeesAPrivateCopyThatIsRemoved()
    {
        const string Name = "\u00e8 \u65e5\u672c.JPEG";
        _temp.CreateFile("a/" + Name, "image");

        Assert.Equal("image"u8.ToArray(), await GetAsync(Name));

        Assert.Equal(2, _encoder.Inputs.Count);
        Assert.All(_encoder.Inputs, path =>
        {
            Assert.Equal("thumbnail-work", Path.GetFileName(Path.GetDirectoryName(path)));
            Assert.Matches("^[0-9a-f]{32}\\.JPEG$", Path.GetFileName(path));
        });
        AssertNothingLeft();
    }

    [Fact]
    public async Task FolderReplacedByLinkBeforeTheCopy_IsRefused()
    {
        await AssertErrorAsync(FileManagerError.OutsideRoot, sourceChecked: _ => RedirectFolder());

        Assert.Empty(_encoder.Inputs);
        AssertNothingLeft();
    }

    [Fact]
    public async Task FolderReplacedByLinkWhileEncoding_HasNoEffect()
    {
        Links.Require();
        _encoder.Encoding = (_, _) =>
        {
            RedirectFolder();
            return null;
        };

        Assert.Equal("image"u8.ToArray(), await GetAsync("dir/x.png"));
        AssertNothingLeft();
    }

    [Fact]
    public async Task ReplacedByNamedPipeBeforeTheCopy_DoesNotBlock()
    {
        await AssertErrorAsync(FileManagerError.NotAFile, sourceChecked: source =>
        {
            File.Delete(source.FullPath);
            NamedPipes.Create(source.FullPath);
        });

        Assert.Empty(_encoder.Inputs);
        AssertNothingLeft();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedAroundTheCopy_IsModified(bool before)
    {
        void Change(ResolvedPath source) => File.WriteAllText(source.FullPath, "another image");

        await AssertErrorAsync(FileManagerError.Modified, before ? Change : null, before ? null : Change);

        Assert.Empty(_encoder.Inputs);
        AssertNothingLeft();
    }

    [Fact]
    public async Task FailedEncoding_RemovesTheCopy()
    {
        _encoder.Encoding = (_, _) => throw new InvalidDataException();

        await AssertErrorAsync(FileManagerError.Unsupported);

        AssertNothingLeft();
    }

    private void RedirectFolder()
    {
        Directory.Move(_temp.Combine("a", "dir"), _temp.Combine("a", "old"));
        Links.Directory(_temp.Combine("a", "dir"), _temp.Combine("outside"));
    }

    private void AssertNothingLeft()
    {
        Assert.Empty(Directory.GetFileSystemEntries(WorkFolder));
    }

    private async Task<byte[]> GetAsync(string path, Action<ResolvedPath>? sourceChecked = null, Action<ResolvedPath>? sourceCopied = null)
    {
        var provider = new FakeRootProvider();
        provider.Roots.Add(new RootFolder { Id = "a", Path = _temp.Combine("a") });
        var cache = new ThumbnailCache(FakePaths.Create(_temp.Combine("cache")), NullLogger<ThumbnailCache>.Instance);
        using var service = new ThumbnailService(new FileBrowserService(provider), _encoder, cache, NullLogger<ThumbnailService>.Instance)
        {
            SourceChecked = sourceChecked,
            SourceCopied = sourceCopied,
        };
        var thumbnail = await service.GetAsync("a", path, 320, Token).WaitAsync(TimeSpan.FromSeconds(30), Token);
        return thumbnail.Content;
    }

    private async Task AssertErrorAsync(
        FileManagerError expected,
        Action<ResolvedPath>? sourceChecked = null,
        Action<ResolvedPath>? sourceCopied = null)
    {
        var exception = await Assert.ThrowsAsync<FileManagerException>(() => GetAsync("dir/x.png", sourceChecked, sourceCopied));
        Assert.Equal(expected, exception.Error);
        Assert.True(File.Exists(Source) || sourceChecked is not null);
    }
}
