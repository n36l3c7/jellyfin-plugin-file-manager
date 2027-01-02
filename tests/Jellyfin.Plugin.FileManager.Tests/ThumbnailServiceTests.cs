using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Model.Drawing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class ThumbnailServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeRootProvider _provider = new();
    private readonly FakeImageEncoder _encoder = new();
    private readonly ManualResetEventSlim _continue = new();
    private readonly SemaphoreSlim _started = new(0);
    private readonly ThumbnailService _service;

    public ThumbnailServiceTests()
    {
        _provider.Roots.Add(new RootFolder { Id = "a", Path = _temp.CreateDirectory("a") });
        _service = CreateService(CreateCache());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string CacheFolder => _temp.Combine("cache", "filemanager", "thumbnails");

    private string WorkFolder => _temp.Combine("cache", "filemanager", "thumbnail-work");

    public void Dispose()
    {
        _continue.Set();
        _service.Dispose();
        _continue.Dispose();
        _started.Dispose();
        _temp.Dispose();
    }

    [Theory]
    [InlineData("x.jpg")]
    [InlineData("x.JPEG")]
    [InlineData("x.png")]
    [InlineData("x.webp")]
    [InlineData("x.gif")]
    [InlineData("x.bmp")]
    public async Task Get_EncodesSupportedTypes(string name)
    {
        _temp.CreateFile("a/dir/" + name, "image");

        var thumbnail = await GetAsync("dir/" + name, 640);

        Assert.Equal("image"u8.ToArray(), thumbnail.Content);
        Assert.Equal("image/webp", thumbnail.ContentType);
        Assert.Equal((640, 640), (_encoder.LastOptions!.MaxWidth, _encoder.LastOptions.MaxHeight));
        Assert.Null(_encoder.LastOptions.Width);
        Assert.Null(_encoder.LastOptions.Height);
        Assert.True(_encoder.LastAutoOrient);
        Assert.Equal(thumbnail.Key + ".webp", Path.GetFileName(Assert.Single(Files(CacheFolder))));
        Assert.Matches("^[0-9a-f]{64}$", thumbnail.Key);
    }

    [Fact]
    public async Task Get_WithoutWebpSupport_UsesJpeg()
    {
        _encoder.SupportedOutputFormats = [ImageFormat.Jpg, ImageFormat.Png];
        _temp.CreateFile("a/x.png", "image");

        Assert.Equal("image/jpeg", (await GetAsync("x.png")).ContentType);
    }

    [Theory]
    [InlineData("x.svg")]
    [InlineData("x.avif")]
    [InlineData("x.mp4")]
    [InlineData("x.jpg.txt")]
    [InlineData("jpg")]
    public async Task Get_OtherTypes_AreUnsupported(string name)
    {
        _temp.CreateFile("a/" + name, "image");

        await AssertErrorAsync(FileManagerError.Unsupported, name);
        Assert.Equal(0, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_LinkToAnotherType_IsUnsupported()
    {
        // The encoder would treat the target as what its real name says.
        _temp.CreateFile("a/real.svg", "image");
        Links.File(_temp.Combine("a", "x.png"), _temp.Combine("a", "real.svg"));

        await AssertErrorAsync(FileManagerError.Unsupported, "x.png");
        Assert.Equal(0, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_Links_FollowTheRulesOfDownloads()
    {
        _temp.CreateFile("a/real.png", "inside");
        _temp.CreateFile("outside.png", "outside");
        Links.File(_temp.Combine("a", "in.png"), _temp.Combine("a", "real.png"));
        Links.File(_temp.Combine("a", "out.png"), _temp.Combine("outside.png"));

        Assert.Equal("inside"u8.ToArray(), (await GetAsync("in.png")).Content);
        await AssertErrorAsync(FileManagerError.OutsideRoot, "out.png");
    }

    [Theory]
    [InlineData("missing.png", FileManagerError.NotFound)]
    [InlineData("dir.png", FileManagerError.NotAFile)]
    [InlineData("../x.png", FileManagerError.InvalidPath)]
    [InlineData(".trash/x.png", FileManagerError.InvalidPath)]
    public async Task Get_InvalidPath_IsRejected(string path, FileManagerError expected)
    {
        _temp.CreateDirectory("a", "dir.png");

        await AssertErrorAsync(expected, path);
    }

    [Fact]
    public async Task Get_UnknownRoot_IsRejected()
    {
        var exception = await Assert.ThrowsAsync<FileManagerException>(() => _service.GetAsync("b", "x.png", 320, Token));

        Assert.Equal(FileManagerError.RootNotFound, exception.Error);
    }

    [Fact]
    public async Task Get_NamedPipe_IsRejectedWithoutBlocking()
    {
        NamedPipes.Create(_temp.Combine("a", "x.png"));

        await AssertErrorAsync(FileManagerError.NotAFile, "x.png");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-320)]
    [InlineData(321)]
    [InlineData(10_000)]
    public async Task Get_OtherSizes_AreRejected(int size)
    {
        _temp.CreateFile("a/x.png", "image");

        var exception = await Assert.ThrowsAsync<FileManagerException>(() => GetAsync("x.png", size));

        Assert.Equal(FileManagerError.InvalidPath, exception.Error);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task Get_LargeFile_IsNotDecoded(int excess, bool accepted)
    {
        _encoder.Encoding = (_, output) =>
        {
            File.WriteAllText(output, "small");
            return null;
        };
        using (var file = File.Create(_temp.Combine("a", "x.png")))
        {
            file.SetLength(ThumbnailService.MaxSourceBytes + excess);
        }

        if (accepted)
        {
            await GetAsync("x.png");
        }
        else
        {
            await AssertErrorAsync(FileManagerError.TooLarge, "x.png");
        }

        Assert.Equal(accepted ? 1 : 0, _encoder.Encodings);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(60_000, 60_000)]
    [InlineData(40_001, 1000)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public async Task Get_ImplausibleDimensions_AreNotDecoded(int width, int height)
    {
        _encoder.Dimensions = new ImageDimensions(width, height);
        _temp.CreateFile("a/x.png", "image");

        await AssertErrorAsync(FileManagerError.Unsupported, "x.png");
        Assert.Equal(0, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_Undecodable_IsUnsupportedAndLeavesNothingBehind()
    {
        _temp.CreateFile("a/x.png", "not an image");
        var outcomes = new Func<string, string, string?>[]
        {
            (_, _) => throw new InvalidDataException(_temp.Path),
            (_, _) => throw new ArgumentNullException(),
            (input, _) => input,
            (_, output) =>
            {
                File.Delete(output);
                return null;
            },
            (_, output) =>
            {
                File.WriteAllText(output, string.Empty);
                return null;
            },
        };

        foreach (var outcome in outcomes)
        {
            _encoder.Encoding = outcome;
            await AssertErrorAsync(FileManagerError.Unsupported, "x.png");
        }

        Assert.Empty(Files(CacheFolder));
        Assert.Equal(outcomes.Length, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_WithoutUsableEncoder_IsUnsupported()
    {
        _temp.CreateFile("a/x.png", "image");

        _encoder.SupportsImageEncoding = false;
        await AssertErrorAsync(FileManagerError.Unsupported, "x.png");
        _encoder.SupportsImageEncoding = true;
        _encoder.SupportedInputFormats = [];
        await AssertErrorAsync(FileManagerError.Unsupported, "x.png");

        Assert.Equal(0, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_Again_ComesFromTheCacheUntilTheSourceChanges()
    {
        var path = _temp.CreateFile("a/x.png", "image");

        var first = await GetAsync("x.png");
        var second = await GetAsync("x.png");
        Assert.Equal(first.Key, second.Key);
        Assert.Equal(first.Content, second.Content);
        Assert.Equal(1, _encoder.Encodings);

        Assert.NotEqual(first.Key, (await GetAsync("x.png", 160)).Key);
        Assert.Equal(2, _encoder.Encodings);

        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.NotEqual(first.Key, (await GetAsync("x.png")).Key);
        Assert.Equal(3, _encoder.Encodings);

        File.Delete(path);
        await AssertErrorAsync(FileManagerError.NotFound, "x.png");
    }

    [Fact]
    public async Task Get_EmptyCacheFile_IsReplaced()
    {
        _temp.CreateFile("a/x.png", "image");
        await GetAsync("x.png");
        File.WriteAllText(Assert.Single(Files(CacheFolder)), string.Empty);

        Assert.NotEmpty((await GetAsync("x.png")).Content);
        Assert.Equal(2, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_Concurrently_SharesOneGeneration()
    {
        _temp.CreateFile("a/x.png", "image");
        _encoder.Encoding = Pause;
        using var impatient = new CancellationTokenSource();

        var first = _service.GetAsync("a", "x.png", 320, impatient.Token);
        await _started.WaitAsync(Token);
        var others = Enumerable.Range(0, 5).Select(_ => GetAsync("x.png")).ToList();

        // The client that started it leaves, which must not affect the others.
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        _continue.Set();

        foreach (var thumbnail in await Task.WhenAll(others))
        {
            Assert.Equal("image"u8.ToArray(), thumbnail.Content);
        }

        Assert.Equal(1, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_ManyImages_EncodesTwoAtATimeAndSkipsAbandonedRequests()
    {
        foreach (var name in new[] { "1", "2", "3", "4" })
        {
            _temp.CreateFile($"a/{name}.png", "image");
        }

        _encoder.Encoding = Pause;
        using var impatient = new CancellationTokenSource();
        var running = new List<Task<Thumbnail>> { GetAsync("1.png"), GetAsync("2.png") };
        await _started.WaitAsync(Token);
        await _started.WaitAsync(Token);

        var abandoned = _service.GetAsync("a", "3.png", 320, impatient.Token);
        running.Add(GetAsync("4.png"));
        Assert.False(await _started.WaitAsync(200, Token));
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);

        _continue.Set();
        await Task.WhenAll(running);
        Assert.Equal(3, _encoder.Encodings);

        // An abandoned request does not get in the way of a later one.
        await GetAsync("3.png");
        Assert.Equal(4, _encoder.Encodings);
    }

    [Fact]
    public async Task Cache_DropsTheLeastRecentlyUsedFiles()
    {
        using var service = CreateService(CreateCache(250));
        var names = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            _temp.CreateFile($"a/{i}.png", new string('x', 100));
            var thumbnail = await service.GetAsync("a", $"{i}.png", 320, Token);
            names.Add(Path.Combine(CacheFolder, thumbnail.Key + ".webp"));
            File.SetLastWriteTimeUtc(names[i], DateTime.UtcNow.AddHours(i - 10));
        }

        // Used again, which makes the other one the oldest.
        await service.GetAsync("a", "0.png", 320, Token);
        _temp.CreateFile("a/2.png", new string('x', 100));
        await service.GetAsync("a", "2.png", 320, Token);

        Assert.True(File.Exists(names[0]));
        Assert.False(File.Exists(names[1]));
        Assert.Equal(2, Files(CacheFolder).Length);
    }

    [Fact]
    public async Task Get_LargeImages_AreEncodedAlone()
    {
        foreach (var name in new[] { "1", "2", "3" })
        {
            _temp.CreateFile($"a/{name}.png", "image");
        }

        _encoder.Dimensions = new ImageDimensions(4001, 4000);
        _encoder.Encoding = Pause;
        var running = new[] { GetAsync("1.png"), GetAsync("2.png"), GetAsync("3.png") };

        await _started.WaitAsync(Token);
        Assert.False(await _started.WaitAsync(200, Token));

        _continue.Set();
        await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Equal(3, _encoder.Encodings);
    }

    [Fact]
    public async Task Get_ImagesUpToTheSharedLimit_AreEncodedTogether()
    {
        _temp.CreateFile("a/1.png", "image");
        _temp.CreateFile("a/2.png", "image");
        _encoder.Dimensions = new ImageDimensions(4000, 4000);
        _encoder.Encoding = Pause;
        var running = new[] { GetAsync("1.png"), GetAsync("2.png") };

        Assert.True(await _started.WaitAsync(TimeSpan.FromSeconds(30), Token));
        Assert.True(await _started.WaitAsync(TimeSpan.FromSeconds(30), Token));

        _continue.Set();
        await Task.WhenAll(running);
    }

    [Fact]
    public async Task Get_CacheNotWritable_StillReturnsTheImage()
    {
        _temp.CreateFile("a/x.png", "image");
        var thumbnail = await GetAsync("x.png");

        // Nothing can be renamed over a folder.
        var stored = Assert.Single(Files(CacheFolder));
        File.Delete(stored);
        Directory.CreateDirectory(stored);

        Assert.Equal(thumbnail.Content, (await GetAsync("x.png")).Content);
        Assert.Equal(2, _encoder.Encodings);
        Assert.Empty(Files(WorkFolder));
    }

    [Fact]
    public void Trim_DeletesOnlyItsOwnFiles()
    {
        var hash = new string('a', 64);
        var work = new string('b', 32);
        string[] unrelated = [hash + ".png", "x" + hash + ".jpg", "notes.txt", hash[1..] + ".webp"];
        foreach (var name in unrelated.Append(hash + ".webp"))
        {
            _temp.CreateFile("cache/filemanager/thumbnails/" + name, new string('x', 300));
        }

        string[] kept = ["notes.txt", work + "b.png", new string('c', 32) + ".png"];
        foreach (var name in kept.Append(work + ".jpeg").Append(work + ".tmp"))
        {
            var path = _temp.CreateFile("cache/filemanager/thumbnail-work/" + name, "x");
            if (name != kept[2])
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-2));
            }
        }

        // Starting the service is enough.
        using var service = CreateService(CreateCache(250));

        Assert.Equal(unrelated.Order(), Files(CacheFolder).Select(Path.GetFileName).Order());
        Assert.Equal(kept.Order(), Files(WorkFolder).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData("filemanager")]
    [InlineData("filemanager/thumbnails")]
    [InlineData("filemanager/thumbnail-work")]
    public async Task CacheRedirectedByALink_IsNotUsed(string folder)
    {
        _temp.CreateFile("a/x.png", "image");
        var victim = _temp.CreateFile("elsewhere/" + new string('a', 64) + ".webp", new string('x', 300));
        File.SetLastWriteTimeUtc(victim, DateTime.UtcNow.AddYears(-1));
        var link = _temp.Combine(["cache", .. folder.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Links.Directory(link, _temp.Combine("elsewhere"));
        var logger = new CountingLogger();
        var cache = new ThumbnailCache(FakePaths.Create(_temp.Combine("cache")), logger) { MaxBytes = 250 };
        using var service = CreateService(cache);

        for (var i = 0; i < 2; i++)
        {
            var exception = await Assert.ThrowsAsync<FileManagerException>(() => service.GetAsync("a", "x.png", 320, Token));
            Assert.Equal(FileManagerError.Unsupported, exception.Error);
        }

        cache.Trim();
        Assert.Equal(victim, Assert.Single(Files(_temp.Combine("elsewhere"))));
        Assert.Equal(1, logger.Count);
        Assert.Equal(0, _encoder.Encodings);
    }

    [Fact]
    public async Task CacheFileReplacedByALink_IsNotFollowed()
    {
        _temp.CreateFile("a/x.png", "image");
        var secret = _temp.CreateFile("secret", "secret");
        await GetAsync("x.png");
        var stored = Assert.Single(Files(CacheFolder));
        File.Delete(stored);
        Links.File(stored, secret);

        Assert.Equal("image"u8.ToArray(), (await GetAsync("x.png")).Content);

        // The link itself was replaced.
        Assert.Equal("secret", File.ReadAllText(secret));
        Assert.Null(new FileInfo(stored).LinkTarget);
        Assert.Equal("image", File.ReadAllText(stored));
    }

    [Fact]
    public async Task ServerCacheBelowALink_Works()
    {
        _temp.CreateFile("a/x.png", "image");
        _temp.CreateDirectory("real");
        Links.Directory(_temp.Combine("linked"), _temp.Combine("real"));
        using var service = CreateService(new ThumbnailCache(FakePaths.Create(_temp.Combine("linked")), NullLogger<ThumbnailCache>.Instance));

        await service.GetAsync("a", "x.png", 320, Token);
        await service.GetAsync("a", "x.png", 320, Token);

        Assert.Equal(1, _encoder.Encodings);
    }

    [Fact]
    public async Task CacheFolders_ArePrivate()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix only.");
        _temp.CreateFile("a/x.png", "image");

        await GetAsync("x.png");

        foreach (var folder in new[] { CacheFolder, WorkFolder })
        {
            Assert.Equal(Convert.ToInt32("700", 8), (int)Permissions.Get(folder) & 0x1FF);
        }
    }

    private static string[] Files(string folder)
    {
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private ThumbnailCache CreateCache(long maxBytes = long.MaxValue)
    {
        return new ThumbnailCache(FakePaths.Create(_temp.Combine("cache")), NullLogger<ThumbnailCache>.Instance) { MaxBytes = maxBytes };
    }

    private ThumbnailService CreateService(ThumbnailCache cache)
    {
        return new ThumbnailService(new FileBrowserService(_provider), _encoder, cache, NullLogger<ThumbnailService>.Instance);
    }

    private Task<Thumbnail> GetAsync(string path, int size = 320)
    {
        return _service.GetAsync("a", path, size, Token);
    }

    private async Task AssertErrorAsync(FileManagerError expected, string path)
    {
        var exception = await Assert.ThrowsAsync<FileManagerException>(() => GetAsync(path));
        Assert.Equal(expected, exception.Error);
        Assert.DoesNotContain(_temp.Path, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private string? Pause(string input, string output)
    {
        _started.Release();
        _continue.Wait(TimeSpan.FromMinutes(1));
        return null;
    }

    private sealed class CountingLogger : ILogger<ThumbnailCache>
    {
        public int Count { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Count++;
    }
}
