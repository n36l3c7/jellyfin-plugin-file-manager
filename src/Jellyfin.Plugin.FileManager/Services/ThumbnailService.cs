using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Security;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Model.Drawing;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Creates thumbnails of images with the image encoder of the server.
/// </summary>
public sealed partial class ThumbnailService : IDisposable
{
    /// <summary>
    /// The size of a thumbnail if the client does not ask for one.
    /// </summary>
    internal const int DefaultSize = 320;

    /// <summary>
    /// The largest file that is decoded.
    /// </summary>
    internal const long MaxSourceBytes = 64 * 1024 * 1024;

    /// <summary>
    /// The largest image that is decoded, in pixels. Each takes about nine bytes of
    /// memory at the peak, and a tiny file can declare any number of them.
    /// </summary>
    internal const long MaxSourcePixels = 40_000_000;

    /// <summary>
    /// The largest image that is decoded at the same time as another one, in pixels.
    /// </summary>
    internal const long MaxSharedPixels = 16_000_000;

    private const int MaxConcurrentEncodings = 2;
    private const int Quality = 80;
    private const int CopyBufferSize = 128 * 1024;

    private static readonly int[] Sizes = [160, DefaultSize, 640];

    // Nothing that can refer to other files, such as SVG, belongs here.
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp",
    };

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Generation> _generations = new(StringComparer.Ordinal);

    // Bounds the copies on the disk. Held from the copy to the end.
    private readonly SemaphoreSlim _slots = new(MaxConcurrentEncodings);

    // Bounds the memory. Large images take all places, one such image at a time.
    private readonly SemaphoreSlim _encodings = new(MaxConcurrentEncodings);
    private readonly SemaphoreSlim _largeImage = new(1);
    private readonly FileBrowserService _browser;
    private readonly IImageEncoder _encoder;
    private readonly ThumbnailCache _cache;
    private readonly ILogger<ThumbnailService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThumbnailService"/> class.
    /// </summary>
    /// <param name="browser">The read-only file service.</param>
    /// <param name="encoder">The image encoder of the server.</param>
    /// <param name="cache">The thumbnail cache.</param>
    /// <param name="logger">The logger.</param>
    public ThumbnailService(FileBrowserService browser, IImageEncoder encoder, ThumbnailCache cache, ILogger<ThumbnailService> logger)
    {
        _browser = browser;
        _encoder = encoder;
        _cache = cache;
        _logger = logger;

        // Left behind if the server was stopped while it created thumbnails.
        _cache.Trim();
    }

    /// <summary>
    /// Gets a callback invoked after the source was checked and before it is copied. Tests use it to interfere.
    /// </summary>
    internal Action<ResolvedPath>? SourceChecked { get; init; }

    /// <summary>
    /// Gets a callback invoked after the source was copied and before it is checked again. Tests use it to interfere.
    /// </summary>
    internal Action<ResolvedPath>? SourceCopied { get; init; }

    /// <summary>
    /// Gets the thumbnail of an image, creating it if needed.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The file path relative to the root.</param>
    /// <param name="size">The largest width and height: 160, 320 or 640.</param>
    /// <param name="cancellationToken">Signals that the client disconnected.</param>
    /// <returns>The thumbnail.</returns>
    /// <exception cref="FileManagerException">The file is not accessible or not a supported image, or the size is invalid.</exception>
    public Task<Thumbnail> GetAsync(string rootId, string? path, int size, CancellationToken cancellationToken)
    {
        if (!Sizes.Contains(size))
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "The thumbnail size must be 160, 320 or 640.");
        }

        return FileSystemErrors.RunAsync(async () =>
        {
            // Resolved on every request, so the cache never answers for a file that became inaccessible.
            var source = _browser.ResolveFile(rootId, path);
            var format = RequireSupported(source);
            if (!_cache.IsUsable())
            {
                throw Unsupported();
            }

            var version = ReadVersion(source);
            if (version.Length > MaxSourceBytes)
            {
                throw TooLarge();
            }

            var key = KeyOf(source, version, size, format);
            var (extension, contentType) = format == ImageFormat.Webp
                ? (".webp", MediaTypeNames.Image.Webp)
                : (".jpg", MediaTypeNames.Image.Jpeg);
            var name = key + extension;
            var content = _cache.Find(name)
                ?? await GenerateAsync(name, () => CreateAsync(source, version, size, format, name), cancellationToken).ConfigureAwait(false);
            return new Thumbnail(key, contentType, content);
        });
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _slots.Dispose();
        _encodings.Dispose();
        _largeImage.Dispose();
    }

    private static string KeyOf(ResolvedPath source, SourceVersion version, int size, ImageFormat format)
    {
        // No path contains a null character, so different values never look the same.
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{source.FullPath}\0{version.Length}\0{version.Modified.Ticks}\0{size}\0{format}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // Opening the file also proves that it is a regular file inside the root.
    private static SourceVersion ReadVersion(ResolvedPath source)
    {
        using var file = SafeFile.OpenRead(source);
        return ReadVersion(file);
    }

    private static SourceVersion ReadVersion(FileStream file)
    {
        return new SourceVersion(RandomAccess.GetLength(file.SafeFileHandle), File.GetLastWriteTimeUtc(file.SafeFileHandle));
    }

    private static FileManagerException Unsupported(Exception? cause = null)
    {
        return new FileManagerException(FileManagerError.Unsupported, "No thumbnail can be created for this file.", cause);
    }

    private static FileManagerException TooLarge()
    {
        return new FileManagerException(FileManagerError.TooLarge, "The image is too large for a thumbnail.");
    }

    private static FileManagerException Modified()
    {
        return new FileManagerException(FileManagerError.Modified, "The image was changed while its thumbnail was created.");
    }

    private ImageFormat RequireSupported(ResolvedPath source)
    {
        // The encoder goes by the real name, which differs from the requested one for links.
        var extension = Path.GetExtension(source.FullPath);
        if (!Extensions.Contains(extension)
            || !_encoder.SupportsImageEncoding
            || !_encoder.SupportedInputFormats.Contains(extension[1..], StringComparer.OrdinalIgnoreCase))
        {
            throw Unsupported();
        }

        return _encoder.SupportedOutputFormats.Contains(ImageFormat.Webp) ? ImageFormat.Webp : ImageFormat.Jpg;
    }

    // Requests for the same thumbnail share one generation. It gives up its place in
    // the queue when all of them are gone, but is not interrupted once it started.
    private async Task<byte[]> GenerateAsync(string name, Func<Task<byte[]>> create, CancellationToken cancellationToken)
    {
        Generation? generation;
        lock (_gate)
        {
            if (!_generations.TryGetValue(name, out generation))
            {
                generation = new Generation();
                _generations.Add(name, generation);
                generation.Result = Task.Run(() => RunAsync(name, generation, create), CancellationToken.None);

                // If every client is gone by then, nobody else looks at a failure.
                _ = generation.Result.ContinueWith(
                    static task => task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            generation.Waiters++;
        }

        try
        {
            return await generation.Result.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            bool abandoned;
            lock (_gate)
            {
                generation.Waiters--;
                abandoned = generation.Waiters == 0 && !generation.Started;
                if (abandoned)
                {
                    generation.Abandoned = true;
                    _generations.Remove(name);
                }
            }

            if (abandoned)
            {
                await generation.Cancellation.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<byte[]> RunAsync(string name, Generation generation, Func<Task<byte[]>> create)
    {
        await _slots.WaitAsync(generation.Cancellation.Token).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (generation.Abandoned)
                {
                    throw new OperationCanceledException();
                }

                generation.Started = true;
            }

            try
            {
                // An earlier generation may have ended right after the cache was checked.
                return _cache.Find(name) ?? await create().ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _generations.Remove(name);
                }
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    // The encoder opens files by their path and would wait forever for a named pipe.
    // It therefore only ever sees a private copy, made from a file that was opened
    // and verified once, so replacing the original has no effect on it.
    //
    // The copy has a plain name because the encoder leaves a copy of its own in the
    // temporary folder of the server for paths with accents. If the cache path itself
    // has some, that still happens. Those files cannot be told from others, so they stay.
    private async Task<byte[]> CreateAsync(ResolvedPath source, SourceVersion version, int size, ImageFormat format, string name)
    {
        SourceChecked?.Invoke(source);
        var input = _cache.CreateWorkPath(Path.GetExtension(source.FullPath));
        var output = _cache.CreateWorkPath(".tmp");
        try
        {
            await CopySourceAsync(source, version, input).ConfigureAwait(false);
            var content = await EncodeAsync(input, version, size, format, output).ConfigureAwait(false);
            try
            {
                _cache.Store(output, name, content.Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileManagerException)
            {
                LogNotStored(ex);
            }

            return content;
        }
        finally
        {
            EntryOperations.BestEffort(() => File.Delete(input.FullPath));
            EntryOperations.BestEffort(() => File.Delete(output.FullPath));
        }
    }

    private async Task CopySourceAsync(ResolvedPath source, SourceVersion version, ResolvedPath target)
    {
        var input = SafeFile.OpenRead(source);
        await using (input.ConfigureAwait(false))
        {
            if (ReadVersion(input) != version)
            {
                throw Modified();
            }

            long total = 0;
            var output = SafeFile.CreateNew(target);
            await using (output.ConfigureAwait(false))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                try
                {
                    int read;
                    while ((read = await input.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > MaxSourceBytes)
                        {
                            throw TooLarge();
                        }

                        await output.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            SourceCopied?.Invoke(source);
            if (total != version.Length || ReadVersion(input) != version)
            {
                throw Modified();
            }
        }
    }

    private async Task<byte[]> EncodeAsync(ResolvedPath input, SourceVersion version, int size, ImageFormat format, ResolvedPath output)
    {
        // Only reads the header.
        var dimensions = RunEncoder(() => _encoder.GetImageSize(input.FullPath));
        var pixels = (long)dimensions.Width * dimensions.Height;
        if (dimensions.Width <= 0 || dimensions.Height <= 0 || pixels > MaxSourcePixels)
        {
            throw Unsupported();
        }

        var large = pixels > MaxSharedPixels;
        if (large)
        {
            // Two images that each held one place would wait for each other forever.
            await _largeImage.WaitAsync().ConfigureAwait(false);
        }

        var places = 0;
        try
        {
            for (; places < (large ? MaxConcurrentEncodings : 1); places++)
            {
                await _encodings.WaitAsync().ConfigureAwait(false);
            }

            var options = new ImageProcessingOptions
            {
                MaxWidth = size,
                MaxHeight = size,
                Quality = Quality,
                SupportedOutputFormats = [format],
            };
            var written = RunEncoder(() => _encoder.EncodeImage(
                input.FullPath, version.Modified, output.FullPath, true, null, Quality, options, format));

            // The encoder returns the original path instead of failing for some files.
            if (!string.Equals(written, output.FullPath, StringComparison.Ordinal) || !File.Exists(output.FullPath))
            {
                throw Unsupported();
            }
        }
        finally
        {
            if (places > 0)
            {
                _encodings.Release(places);
            }

            if (large)
            {
                _largeImage.Release();
            }
        }

        var content = await File.ReadAllBytesAsync(output.FullPath).ConfigureAwait(false);
        return content.Length > 0 ? content : throw Unsupported();
    }

    private T RunEncoder<T>(Func<T> run)
    {
        try
        {
            return run();
        }
        catch (Exception ex)
        {
            // The encoder reports damaged images with all kinds of exceptions.
            LogFailed(ex);
            throw Unsupported(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "An image cannot be decoded")]
    private partial void LogFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A thumbnail cannot be stored in the cache")]
    private partial void LogNotStored(Exception exception);

    private sealed record SourceVersion(long Length, DateTime Modified);

    // Everything but the result is guarded by the lock of the service.
    private sealed class Generation
    {
        public Task<byte[]> Result { get; set; } = null!;

        // Never disposed: it has no timer, and the last client may still cancel it.
        public CancellationTokenSource Cancellation { get; } = new();

        public int Waiters { get; set; }

        public bool Started { get; set; }

        public bool Abandoned { get; set; }
    }
}
