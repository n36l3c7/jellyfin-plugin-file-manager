using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Writes files and folders as a zip archive straight to a stream, without a
/// temporary file. Symbolic links, special files and unreadable entries are left out.
/// </summary>
public sealed partial class ArchiveDownloadService
{
    private const int CopyBufferSize = 128 * 1024;
    private const int MaxItems = 200_000;
    private const int MaxNameCharacters = 16_000_000;
    private const int MaxSelectedPaths = 1000;
    private const string FallbackName = "archive";

    // What the archive format can express.
    private static readonly DateTime MinTimestamp = new(1980, 1, 1);
    private static readonly DateTime MaxTimestamp = new(2107, 12, 31, 23, 59, 58);

    private readonly IRootProvider _rootProvider;
    private readonly ILogger<ArchiveDownloadService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArchiveDownloadService"/> class.
    /// </summary>
    /// <param name="rootProvider">The source of configured roots.</param>
    /// <param name="logger">The logger.</param>
    public ArchiveDownloadService(IRootProvider rootProvider, ILogger<ArchiveDownloadService> logger)
    {
        _rootProvider = rootProvider;
        _logger = logger;
    }

    /// <summary>
    /// Gets the largest number of files and folders in one archive, including
    /// those left out. The zip writer keeps them all in memory. Tests lower it.
    /// </summary>
    internal int ItemLimit { get; init; } = MaxItems;

    /// <summary>
    /// Gets the largest total length of the entry names in one archive. Tests lower it.
    /// </summary>
    internal int NameCharacterLimit { get; init; } = MaxNameCharacters;

    /// <summary>
    /// Validates that a path points to an existing file or folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The path relative to the root. Null or empty means the root itself.</param>
    /// <returns>The validated path and the name of the archive without extension.</returns>
    /// <exception cref="FileManagerException">The path does not exist inside the root.</exception>
    public (ResolvedPath Source, string Name) Resolve(string rootId, string? relativePath)
    {
        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var source = PathGuard.Resolve(root, relativePath);
            EntryOperations.RequireAttributes(source);

            // Named after the requested entry, which differs from the real one for links.
            var name = source.RelativePath.Length == 0
                ? ToFileName(root.Name)
                : ToEntryName(source.RelativePath[(source.RelativePath.LastIndexOf('/') + 1)..]);
            return (source, name);
        });
    }

    /// <summary>
    /// Validates several paths to put in one archive. Duplicates and items inside
    /// a selected folder are dropped. Names in the archive are relative to the
    /// deepest folder that contains all the paths.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="paths">The paths relative to the root. None may be the root itself.</param>
    /// <param name="skipMissing">Whether to leave out items that no longer exist, unless none is left.</param>
    /// <returns>The items and the name of the archive.</returns>
    /// <exception cref="FileManagerException">There are no paths or too many, or one of them is not allowed or does not exist.</exception>
    public ArchiveSelection ResolveSelection(string rootId, IReadOnlyList<string> paths, bool skipMissing = false)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "No items were given.");
        }

        if (paths.Count > MaxSelectedPaths)
        {
            throw new FileManagerException(FileManagerError.TooLarge, "Too many items were selected for one archive.");
        }

        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var found = new List<ResolvedPath>(paths.Count);
            FileManagerException? missing = null;

            // The folders above the requested items, as far as all of them share them.
            string[]? common = null;
            foreach (var path in paths)
            {
                var source = PathGuard.Resolve(root, path);
                if (source.RelativePath.Length == 0)
                {
                    throw new FileManagerException(FileManagerError.InvalidPath, "The root folder cannot be part of a selection.");
                }

                var folders = source.RelativePath.Split('/')[..^1];
                common = common is null ? folders : common.Zip(folders).TakeWhile(pair => comparer.Equals(pair.First, pair.Second)).Select(pair => pair.First).ToArray();
                try
                {
                    EntryOperations.RequireAttributes(source);
                    found.Add(source);
                }
                catch (FileManagerException ex) when (skipMissing && ex.Error == FileManagerError.NotFound)
                {
                    missing = ex;
                }
            }

            if (found.Count == 0)
            {
                throw missing!;
            }

            var prefixLength = common!.Sum(folder => folder.Length + 1);
            var selected = found.Select(source => source.RelativePath).ToHashSet(comparer);
            var items = found
                .DistinctBy(source => source.RelativePath, comparer)
                .Where(source => !IsInside(source.RelativePath, selected))
                .Select(source => (source, ToEntryName(source.RelativePath[prefixLength..])))
                .ToArray();
            var name = common!.Length == 0 ? ToFileName(root.Name) : ToEntryName(common[^1]);
            return new ArchiveSelection(root.Id, name, items);
        });
    }

    /// <summary>
    /// Writes the archive. Nothing is written if the file or folder itself cannot
    /// be read. After any other failure the archive is left without its index, so
    /// that it cannot be mistaken for a complete one.
    /// </summary>
    /// <param name="source">The validated path.</param>
    /// <param name="name">The name of the file or folder inside the archive.</param>
    /// <param name="output">The stream to write to. Only asynchronous operations are used.</param>
    /// <param name="cancellationToken">Stops writing.</param>
    /// <returns>The number of entries that were left out.</returns>
    /// <exception cref="FileManagerException">A file or folder cannot be read, or there are too many.</exception>
    public Task<int> WriteAsync(ResolvedPath source, string name, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        return WriteAsync([(source, name)], 0, output, cancellationToken);
    }

    /// <summary>
    /// Writes the archive of several items. An item that cannot be read is left
    /// out, like the contents of a folder. After any other failure the archive is
    /// left without its index.
    /// </summary>
    /// <param name="selection">The validated items.</param>
    /// <param name="output">The stream to write to. Only asynchronous operations are used.</param>
    /// <param name="cancellationToken">Stops writing.</param>
    /// <returns>The number of entries that were left out.</returns>
    /// <exception cref="FileManagerException">There are too many files and folders.</exception>
    public Task<int> WriteAsync(ArchiveSelection selection, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);

        return WriteAsync(selection.Items, 1, output, cancellationToken);
    }

    // Items at depth 0 must be readable, deeper ones are left out if they are not.
    private async Task<int> WriteAsync(
        IReadOnlyList<(ResolvedPath Source, string EntryName)> items,
        int depth,
        Stream output,
        CancellationToken cancellationToken)
    {
        try
        {
            return await FileSystemErrors.RunAsync(async () =>
            {
                var stream = new DeferredWriteStream(output);
                await using (stream.ConfigureAwait(false))
                {
                    // Disposing the archive writes its index, so it only happens on success.
                    // It holds no other resources.
#pragma warning disable CA2000
                    var archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
#pragma warning restore CA2000
                    var budget = new Budget(ItemLimit, NameCharacterLimit);
                    budget.CountItems(items.Count - 1);
                    var skipped = 0;
                    foreach (var (source, entryName) in items)
                    {
                        skipped += await AddAsync(archive, source, entryName, depth, budget, cancellationToken).ConfigureAwait(false);
                    }

                    await archive.DisposeAsync().ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    if (skipped > 0)
                    {
                        LogSkipped(skipped);
                    }

                    return skipped;
                }
            }).ConfigureAwait(false);
        }
        catch (FileManagerException ex)
        {
            LogFailed(ex);
            throw;
        }
    }

    private static async Task<int> AddAsync(
        ZipArchive archive,
        ResolvedPath source,
        string entryName,
        int depth,
        Budget budget,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string[]? names;
        FileStream? file = null;
        try
        {
            var attributes = EntryOperations.RequireAttributes(source);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new FileManagerException(FileManagerError.InvalidPath, "Symbolic links cannot be archived.");
            }

            names = attributes.HasFlag(FileAttributes.Directory) ? ListFolder(source, depth, budget) : null;
            if (names is null)
            {
                file = SafeFile.OpenRead(source);
            }
        }
        catch (Exception ex) when (depth > 0 && ex is (IOException or UnauthorizedAccessException or FileManagerException))
        {
            return 1;
        }

        if (file is not null)
        {
            await using (file.ConfigureAwait(false))
            {
                budget.CountName(entryName);
                await AddFileAsync(archive, file, entryName, cancellationToken).ConfigureAwait(false);
                return 0;
            }
        }

        budget.CountName(entryName);
        budget.CountItems(names!.Length);
        var entry = archive.CreateEntry(entryName + "/", CompressionLevel.NoCompression);
        entry.LastWriteTime = ToTimestamp(FileTimes.ModifiedOf(new DirectoryInfo(source.FullPath)));

        var skipped = 0;
        foreach (var name in names)
        {
            skipped += await AddAsync(archive, source.Child(name), entryName + "/" + ToEntryName(name), depth + 1, budget, cancellationToken).ConfigureAwait(false);
        }

        return skipped;
    }

    private static async Task AddFileAsync(ZipArchive archive, FileStream file, string entryName, CancellationToken cancellationToken)
    {
        // Media is already compressed.
        var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
        entry.LastWriteTime = ToTimestamp(FileTimes.ModifiedOf(file.SafeFileHandle));
        var content = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
        {
            await file.CopyToAsync(content, CopyBufferSize, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string[] ListFolder(ResolvedPath folder, int depth, Budget budget)
    {
        EntryOperations.RequireDepth(depth);
        PathGuard.VerifyUnchanged(folder);

        // One more than allowed is enough to notice that there are too many.
        return Directory.EnumerateFileSystemEntries(folder.FullPath, "*", EntryOperations.EnumerateEverything)
            .Select(path => Path.GetFileName(path))
            .Where(name => !PathGuard.IsTrashName(name))
            .Take(budget.RemainingItems + 1)
            .ToArray();
    }

    // Whether one of the folders above the path is selected too.
    private static bool IsInside(string path, HashSet<string> selected)
    {
        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
        {
            if (selected.Contains(path[..slash]))
            {
                return true;
            }
        }

        return false;
    }

    // Archives store local times.
    private static DateTimeOffset ToTimestamp(DateTime modifiedUtc)
    {
        var modified = modifiedUtc.ToLocalTime();
        return new DateTimeOffset(modified < MinTimestamp ? MinTimestamp : modified > MaxTimestamp ? MaxTimestamp : modified);
    }

    // A backslash is an ordinary character on Unix, but would split the name when
    // the archive is extracted on Windows.
    private static string ToEntryName(string name)
    {
        return name.Replace('\\', '_');
    }

    // The name of a root is free text.
    private static string ToFileName(string name)
    {
        var safe = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c, StringComparison.Ordinal) ? '_' : c))
            .Trim(' ', '.');
        return safe.Length == 0 ? FallbackName : safe;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} links, special files or unreadable items were left out of an archive download.")]
    private partial void LogSkipped(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An archive download failed.")]
    private partial void LogFailed(Exception exception);

    /// <summary>
    /// What may still be added to an archive.
    /// </summary>
    private sealed class Budget(int items, int nameCharacters)
    {
        private int _nameCharacters = nameCharacters;

        // The files and folders that are downloaded count as well.
        public int RemainingItems { get; private set; } = items - 1;

        public void CountItems(int count)
        {
            RemainingItems -= count;
            Check(RemainingItems);
        }

        public void CountName(string name)
        {
            _nameCharacters -= name.Length;
            Check(_nameCharacters);
        }

        private static void Check(int remaining)
        {
            if (remaining < 0)
            {
                throw new FileManagerException(FileManagerError.TooLarge, "The folder contains too many items for one archive.");
            }
        }
    }
}
