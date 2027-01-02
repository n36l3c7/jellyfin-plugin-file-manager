using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Keeps thumbnails in the cache folder of the server, up to a total size, and the
/// files needed while one is created. The write time of a thumbnail tells when it
/// was last used, because access times are often not recorded.
/// </summary>
public sealed partial class ThumbnailCache
{
    private const long DefaultMaxBytes = 256 * 1024 * 1024;

    /// <summary>
    /// How long a work file is left alone before it counts as abandoned.
    /// </summary>
    private static readonly TimeSpan WorkFileLifetime = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly IApplicationPaths _paths;
    private readonly ILogger<ThumbnailCache> _logger;

    // Unknown until the folder was read once.
    private long? _totalBytes;
    private int _linkReported;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThumbnailCache"/> class.
    /// </summary>
    /// <param name="paths">The server paths.</param>
    /// <param name="logger">The logger.</param>
    public ThumbnailCache(IApplicationPaths paths, ILogger<ThumbnailCache> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <summary>
    /// Gets the total size above which the least recently used files are deleted. Tests lower it.
    /// </summary>
    internal long MaxBytes { get; init; } = DefaultMaxBytes;

    private string PluginFolder => Path.Combine(_paths.CachePath, "filemanager");

    private string Folder => Path.Combine(PluginFolder, "thumbnails");

    private string WorkFolder => Path.Combine(PluginFolder, "thumbnail-work");

    /// <summary>
    /// Deletes the least recently used thumbnails if the cache is too large, and abandoned work files.
    /// </summary>
    public void Trim()
    {
        lock (_gate)
        {
            EntryOperations.BestEffort(() =>
            {
                if (IsUsable())
                {
                    TrimWorkFolder();
                    TrimFolder();
                }
            });
        }
    }

    /// <summary>
    /// Checks that nobody redirected the folders elsewhere with a link, which would
    /// make the plugin write and delete files there.
    /// </summary>
    /// <returns><c>true</c> if the folders may be used. They may not exist yet.</returns>
    internal bool IsUsable()
    {
        foreach (var folder in new[] { PluginFolder, Folder, WorkFolder })
        {
            if (EntryOperations.FindAttributes(folder) is { } attributes && !EntryOperations.IsRealDirectory(attributes))
            {
                if (Interlocked.Exchange(ref _linkReported, 1) == 0)
                {
                    LogUnusable(folder);
                }

                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reads a thumbnail and marks it as used. Links are not followed.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns>The contents, or null if the file is not in the cache.</returns>
    internal byte[]? Find(string name)
    {
        try
        {
            if (!Directory.Exists(Folder))
            {
                return null;
            }

            var path = Resolve(Folder).Child(name);
            PathGuard.VerifyLastComponent(path);

            // Also refuses a link created since, because the open file is then outside the folder.
            using var file = SafeFile.OpenRead(path);
            var content = new byte[file.Length];
            file.ReadExactly(content);
            EntryOperations.BestEffort(() => MarkUsed(file, path));

            // A crash can leave an empty file behind.
            return content.Length > 0 ? content : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileManagerException)
        {
            return null;
        }
    }

    /// <summary>
    /// Picks a random path for a file needed while a thumbnail is created.
    /// </summary>
    /// <param name="extension">The extension, including the dot.</param>
    /// <returns>The path. Its folder exists and nobody else can access it.</returns>
    internal ResolvedPath CreateWorkPath(string extension)
    {
        CreatePrivateFolder(WorkFolder);
        return Resolve(WorkFolder).Child(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)) + extension);
    }

    /// <summary>
    /// Moves a finished thumbnail into the cache.
    /// </summary>
    /// <param name="workFile">The finished file.</param>
    /// <param name="name">The name in the cache.</param>
    /// <param name="length">The size of the file.</param>
    /// <exception cref="IOException">The thumbnail cannot be stored.</exception>
    internal void Store(ResolvedPath workFile, string name, long length)
    {
        CreatePrivateFolder(Folder);
        if (!IsUsable() || EntryMover.Replace(workFile.FullPath, Path.Combine(Folder, name)) != MoveOutcome.Moved)
        {
            throw new IOException("The thumbnail cannot be moved into the cache.");
        }

        lock (_gate)
        {
            _totalBytes += length;
            if (_totalBytes is null || _totalBytes > MaxBytes)
            {
                EntryOperations.BestEffort(TrimFolder);
            }
        }
    }

    // The folder itself is not a link, but the cache folder of the server may be below one.
    private static ResolvedPath Resolve(string folder)
    {
        return PathGuard.Resolve(new RootFolder { Path = folder }, null);
    }

    private static void CreatePrivateFolder(string folder)
    {
        // The images may come from folders other users of the machine cannot read.
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void MarkUsed(FileStream file, ResolvedPath path)
    {
        if (OperatingSystem.IsWindows())
        {
            // A file opened for reading does not allow this.
            File.SetLastWriteTimeUtc(path.FullPath, DateTime.UtcNow);
        }
        else
        {
            File.SetLastWriteTimeUtc(file.SafeFileHandle, DateTime.UtcNow);
        }
    }

    [GeneratedRegex(@"^[0-9a-f]{64}\.(webp|jpg)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ThumbnailName();

    [GeneratedRegex(@"^[0-9a-f]{32}\.[A-Za-z]{3,4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex WorkFileName();

    private void TrimWorkFolder()
    {
        var folder = new DirectoryInfo(WorkFolder);
        if (!folder.Exists)
        {
            return;
        }

        var oldest = DateTime.UtcNow - WorkFileLifetime;
        foreach (var file in folder.EnumerateFiles().Where(file => WorkFileName().IsMatch(file.Name) && file.LastWriteTimeUtc < oldest))
        {
            EntryOperations.BestEffort(file.Delete);
        }
    }

    private void TrimFolder()
    {
        var folder = new DirectoryInfo(Folder);
        if (!folder.Exists)
        {
            _totalBytes = 0;
            return;
        }

        var files = folder.EnumerateFiles().Where(file => ThumbnailName().IsMatch(file.Name)).ToList();
        var total = files.Sum(file => file.Length);
        if (total > MaxBytes)
        {
            // Some room is left, so that not every new file reads the whole folder again.
            var target = MaxBytes / 10 * 9;
            foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc).TakeWhile(_ => total > target))
            {
                EntryOperations.BestEffort(() =>
                {
                    var length = file.Length;
                    file.Delete();
                    total -= length;
                });
            }
        }

        _totalBytes = total;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Thumbnails are disabled because {Path} is a link or not a folder")]
    private partial void LogUnusable(string path);
}
