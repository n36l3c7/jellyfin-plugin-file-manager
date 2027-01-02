using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Drawing;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

internal sealed class FakeRootProvider : IRootProvider
{
    public List<RootFolder> Roots { get; } = [];

    public IReadOnlyList<RootFolder> GetRoots() => Roots;
}

internal sealed class FakeSettings : IPluginSettings
{
    public int TrashRetentionDays { get; set; }

    public long MaxUploadSizeBytes { get; set; }

    public long MaxExtractSizeBytes { get; set; }

    public bool ScanLibraryAfterChanges { get; set; } = true;
}

internal sealed class FakeClock : TimeProvider
{
    private readonly List<FakeTimer> _timers = [];

    public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Gets or sets how much time passes each time the clock is read.
    /// </summary>
    public TimeSpan Step { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => Now;

    public override long GetTimestamp()
    {
        Now += Step;
        return Now.Ticks;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan time)
    {
        Now += time;
        _timers.ForEach(timer => timer.Fire());
    }

    private sealed class FakeTimer(FakeClock clock, Action callback) : ITimer
    {
        private DateTimeOffset? _due;
        private bool _disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _due = _disposed || dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
            return !_disposed;
        }

        public void Fire()
        {
            if (_due <= clock.Now)
            {
                _due = null;
                callback();
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _due = null;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// A library manager that only knows how to queue a scan.
/// </summary>
public class FakeLibraryManager : DispatchProxy
{
    private Action _queue = () => { };

    public static ILibraryManager Create(Action queue)
    {
        var manager = Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)manager)._queue = queue;
        return manager;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Assert.Equal(nameof(ILibraryManager.QueueLibraryScan), targetMethod?.Name);
        _queue();
        return null;
    }
}

/// <summary>
/// Server paths that only know the cache folder.
/// </summary>
public class FakePaths : DispatchProxy
{
    private string _cachePath = string.Empty;

    public static IApplicationPaths Create(string cachePath)
    {
        var paths = Create<IApplicationPaths, FakePaths>();
        ((FakePaths)(object)paths)._cachePath = cachePath;
        return paths;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Assert.Equal("get_" + nameof(IApplicationPaths.CachePath), targetMethod?.Name);
        return _cachePath;
    }
}

/// <summary>
/// An encoder that opens the paths it is given and copies its input, so that tests
/// need no image library.
/// </summary>
internal sealed class FakeImageEncoder : IImageEncoder
{
    private int _encodings;

    public IReadOnlyCollection<string> SupportedInputFormats { get; set; } = ["jpeg", "jpg", "png", "webp", "gif", "bmp", "svg"];

    public IReadOnlyCollection<ImageFormat> SupportedOutputFormats { get; set; } = [ImageFormat.Webp, ImageFormat.Jpg];

    public string Name => "Fake";

    public bool SupportsImageCollageCreation => false;

    public bool SupportsImageEncoding { get; set; } = true;

    /// <summary>
    /// Gets every path the encoder was told to read.
    /// </summary>
    public ConcurrentQueue<string> Inputs { get; } = [];

    public int Encodings => Volatile.Read(ref _encodings);

    public ImageDimensions Dimensions { get; set; } = new(1000, 500);

    public ImageProcessingOptions? LastOptions { get; private set; }

    public bool LastAutoOrient { get; private set; }

    /// <summary>
    /// Gets or sets what happens while an image is encoded. It returns the path to
    /// report, or null for the output path.
    /// </summary>
    public Func<string, string, string?> Encoding { get; set; } = (_, _) => null;

    public ImageDimensions GetImageSize(string path)
    {
        Inputs.Enqueue(path);
        using var file = File.OpenRead(path);
        return Dimensions;
    }

    public string EncodeImage(
        string inputPath,
        DateTime dateModified,
        string outputPath,
        bool autoOrient,
        ImageOrientation? orientation,
        int quality,
        ImageProcessingOptions options,
        ImageFormat outputFormat)
    {
        Interlocked.Increment(ref _encodings);
        Inputs.Enqueue(inputPath);
        LastOptions = options;
        LastAutoOrient = autoOrient;
        File.Copy(inputPath, outputPath);
        return Encoding(inputPath, outputPath) ?? outputPath;
    }

    public string GetImageBlurHash(int xComp, int yComp, string path) => throw new NotSupportedException();

    public void CreateImageCollage(ImageCollageOptions options, string? libraryName) => throw new NotSupportedException();

    public void CreateSplashscreen(IReadOnlyList<string> posters, IReadOnlyList<string> backdrops) => throw new NotSupportedException();

    public int CreateTrickplayTile(ImageCollageOptions options, int quality, int imgWidth, int? imgHeight) => throw new NotSupportedException();
}
