using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Extracts zip archives. Nothing an archive says is trusted: names, sizes and
/// file types are all checked, and everything stays inside one new folder.
/// </summary>
public sealed class ArchiveExtractionService
{
    /// <summary>
    /// The largest number of files and folders created from one archive.
    /// </summary>
    internal const int MaxItems = 100_000;

    private const int MaxPathCharacters = 16_000_000;
    private const string ArchiveExtension = ".zip";
    private const int CopyBufferSize = 128 * 1024;

    /// <summary>
    /// The largest archive index that is loaded, enough for the largest number of
    /// items with long names.
    /// </summary>
    private const long MaxIndexBytes = 32 * 1024 * 1024;

    private readonly IRootProvider _rootProvider;
    private readonly IPluginSettings _settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArchiveExtractionService"/> class.
    /// </summary>
    /// <param name="rootProvider">The source of configured roots.</param>
    /// <param name="settings">The plugin settings.</param>
    public ArchiveExtractionService(IRootProvider rootProvider, IPluginSettings settings)
    {
        _rootProvider = rootProvider;
        _settings = settings;
    }

    /// <summary>
    /// Gets the operation that picks the temporary name of the folder. Tests replace it to provoke collisions.
    /// </summary>
    internal Func<string, string> TemporaryNamer { get; init; } = EntryOperations.TemporaryName;

    /// <summary>
    /// Gets the largest number of files and folders created. Tests lower it.
    /// </summary>
    internal int ItemLimit { get; init; } = MaxItems;

    /// <summary>
    /// Gets the largest total length of the created paths inside the archive, which
    /// bounds the memory an extraction takes. Tests lower it.
    /// </summary>
    internal int PathCharacterLimit { get; init; } = MaxPathCharacters;

    /// <summary>
    /// Gets a callback invoked after each file was extracted. Tests use it to interfere.
    /// </summary>
    internal Action<ResolvedPath>? FileExtracted { get; init; }

    /// <summary>
    /// Extracts an archive into a new folder named after it. The folder appears
    /// under its name only once complete.
    /// </summary>
    /// <param name="rootId">The identifier of the root containing the archive.</param>
    /// <param name="path">The path of the archive relative to its root.</param>
    /// <param name="destinationRootId">The identifier of the destination root.</param>
    /// <param name="destinationPath">The path of the folder that will contain the new folder, relative to the destination root.</param>
    /// <param name="keepBoth">Whether to pick a free name when the name is taken.</param>
    /// <param name="cancellationToken">Cancels the extraction and removes what was written.</param>
    /// <param name="progress">Receives the progress, if anyone follows it.</param>
    /// <returns>The new folder.</returns>
    /// <exception cref="FileManagerException">The archive cannot be extracted.</exception>
    public Task<TransferResult> ExtractAsync(
        string rootId,
        string? path,
        string destinationRootId,
        string? destinationPath,
        bool keepBoth,
        CancellationToken cancellationToken,
        OperationProgress? progress = null)
    {
        return FileSystemErrors.RunAsync(async () =>
        {
            var source = PathGuard.Resolve(_rootProvider.FindRoot(rootId), path);
            EntryOperations.RequireFile(source);
            var archiveName = source.RelativePath[(source.RelativePath.LastIndexOf('/') + 1)..];
            if (!archiveName.EndsWith(ArchiveExtension, StringComparison.OrdinalIgnoreCase))
            {
                throw new FileManagerException(FileManagerError.Unsupported, "Only .zip archives can be extracted.");
            }

            var destinationRoot = _rootProvider.FindRoot(destinationRootId);
            var folder = PathGuard.Resolve(destinationRoot, destinationPath);
            EntryOperations.RequireDirectory(folder);
            var name = archiveName[..^ArchiveExtension.Length];
            PathGuard.ValidateName(name);
            EntryOperations.RequireFree(folder.Child(name), keepBoth);

            try
            {
                var input = new ArchiveIndexStream(SafeFile.OpenRead(source), MaxIndexBytes);
                await using (input.ConfigureAwait(false))
                {
                    return await ExtractAsync(input, destinationRoot, folder, name, keepBoth, progress, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                throw Damaged(ex);
            }
        });
    }

    private async Task<TransferResult> ExtractAsync(
        ArchiveIndexStream input,
        RootFolder destinationRoot,
        ResolvedPath folder,
        string name,
        bool keepBoth,
        OperationProgress? progress,
        CancellationToken cancellationToken)
    {
        var archive = await ZipArchive.CreateAsync(input, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            var (items, skipped, declaredSize) = ReadIndex(archive, input.Length);
            input.IndexLoaded();
            progress?.SetTotals(declaredSize, items.Count);

            var extraction = new Extraction(_settings.MaxExtractSizeBytes, ItemLimit, PathCharacterLimit, progress);
            var stagingPath = folder;
            var finalName = await StagedEntry.WriteAsync(
                folder,
                name,
                isDirectory: true,
                keepBoth,
                TemporaryNamer,
                async staging =>
                {
                    stagingPath = staging.Path;
                    staging.CreateFolder(staging.Path);
                    extraction.Folders.Add(staging.Path);
                    foreach (var item in items)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await ExtractItemAsync(item, staging, extraction, cancellationToken).ConfigureAwait(false);
                        progress?.FinishItem();
                    }

                    // The last moment to cancel: nothing is undone once the folder has its name.
                    cancellationToken.ThrowIfCancellationRequested();
                }).ConfigureAwait(false);

            // The containing folders were created first.
            var permissions = DefaultPermissions.ForFolders();
            StagedEntry.ApplyFolderPermissions(
                extraction.Folders.AsEnumerable().Reverse().Select(created => (created, permissions)),
                stagingPath,
                folder.Child(finalName));
            var known = new KnownEntry(true, false, null, DateTime.UtcNow);
            return new TransferResult(EntryFactory.CreateResult(destinationRoot, folder, finalName, known), skipped);
        }
    }

    // Everything that can be refused without extracting is refused before anything is written.
    private (List<Item> Items, int Skipped, long DeclaredSize) ReadIndex(ZipArchive archive, long archiveLength)
    {
        if (archive.Entries.Count > ItemLimit)
        {
            throw TooManyItems();
        }

        var limit = _settings.MaxExtractSizeBytes;
        var items = new List<Item>(archive.Entries.Count);
        var skipped = 0;
        long declaredSize = 0;
        var unclaimed = archiveLength;
        foreach (var entry in archive.Entries)
        {
            // Entries that share the same data would multiply the work a small archive causes.
            if (entry.CompressedLength < 0 || entry.CompressedLength > unclaimed)
            {
                throw new FileManagerException(FileManagerError.Unsupported, "The archive is damaged.");
            }

            unclaimed -= entry.CompressedLength;

            var (_, isDirectory) = SplitName(entry.FullName);
            switch (TypeOf(entry))
            {
                case UnixFileType.Directory:
                    isDirectory = true;
                    break;
                case UnixFileType.Unknown or UnixFileType.Regular:
                    break;
                default:
                    skipped++;
                    continue;
            }

            if (entry.IsEncrypted)
            {
                throw new FileManagerException(FileManagerError.Unsupported, "Encrypted archives are not supported.");
            }

            if (!isDirectory)
            {
                if (limit > 0 && entry.Length > limit - declaredSize)
                {
                    throw TooLarge();
                }

                // Without a limit, a damaged archive can declare more than fits.
                declaredSize += Math.Min(entry.Length, long.MaxValue - declaredSize);
            }

            items.Add(new Item(entry, isDirectory));
        }

        return (items, skipped, declaredSize);
    }

    private async Task ExtractItemAsync(Item item, StagedEntry staging, Extraction extraction, CancellationToken cancellationToken)
    {
        // Split again rather than kept for all entries, which would take a lot of memory.
        var (segments, _) = SplitName(item.Entry.FullName);
        var target = staging.Path;
        var folderCount = item.IsDirectory ? segments.Length : segments.Length - 1;
        for (var i = 0; i < folderCount; i++)
        {
            EntryOperations.RequireDepth(i + 1);
            target = target.Child(segments[i]);
            if (extraction.KnownFolders.Add(target.FullPath))
            {
                extraction.CountItem(staging.Path, target);
                RefuseDuplicate(() =>
                {
                    staging.CreateFolder(target);
                    return true;
                });
                extraction.Folders.Add(target);
            }
        }

        if (item.IsDirectory)
        {
            return;
        }

        target = target.Child(segments[^1]);
        extraction.CountItem(staging.Path, target);
        extraction.Progress?.StartFile(segments[^1]);
        var output = RefuseDuplicate(() => staging.CreateFile(target));
        await using (output.ConfigureAwait(false))
        {
            await CopyAsync(item.Entry, output, extraction, cancellationToken).ConfigureAwait(false);

            // The file was private until now. It is not forced to the disk, which would
            // be very slow for many files: the archive is still there after a crash.
            EntryOperations.BestEffort(() => SafeFile.SetPermissions(output.SafeFileHandle, () => extraction.FilePermissions));
            EntryOperations.BestEffort(() => File.SetLastWriteTimeUtc(output.SafeFileHandle, item.Entry.LastWriteTime.UtcDateTime));
        }

        // Checked against the number of extracted bytes.
        staging.FileWritten(target, item.Entry.Length);
        FileExtracted?.Invoke(target);
    }

    private static async Task CopyAsync(ZipArchiveEntry entry, FileStream output, Extraction extraction, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            var content = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                long size = 0;
                uint checksum = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    size += read;
                    extraction.CountBytes(read);
                    checksum = Crc32.Append(checksum, buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    extraction.Progress?.AddBytes(read);
                }

                // The zip reader checks neither.
                if (size != entry.Length || checksum != entry.Crc32)
                {
                    throw Damaged(null);
                }
            }

            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static (string[] Segments, bool IsDirectory) SplitName(string name)
    {
        // Counted first, because splitting a name of separators takes far more memory than the name.
        EntryOperations.RequireDepth(name.AsSpan().Count('/') + name.AsSpan().Count('\\'));

        var segments = name.Split('/', '\\');
        var isDirectory = segments.Length > 1 && segments[^1].Length == 0;
        if (isDirectory)
        {
            segments = segments[..^1];
        }

        // Unix allows a colon in names, so a drive letter is refused explicitly.
        if (segments[0] is [var drive, ':'] && char.IsAsciiLetter(drive))
        {
            throw InvalidName(null);
        }

        foreach (var segment in segments)
        {
            try
            {
                PathGuard.ValidateName(segment);
            }
            catch (FileManagerException ex)
            {
                throw InvalidName(ex);
            }
        }

        return (segments, isDirectory);
    }

    // Archives created on Unix store the file mode in the upper half of the attributes.
    private static UnixFileType TypeOf(ZipArchiveEntry entry)
    {
        return (UnixFileType)((entry.ExternalAttributes >> 16) & 0xF000);
    }

    // The folder is new and private, so only the archive itself can have used a
    // name before. That includes names differing in case if the file system ignores it.
    private static T RefuseDuplicate<T>(Func<T> create)
    {
        try
        {
            return create();
        }
        catch (FileManagerException ex) when (ex.Error == FileManagerError.AlreadyExists)
        {
            throw new FileManagerException(FileManagerError.AlreadyExists, "The archive contains duplicate names.", ex);
        }
    }

    private static FileManagerException InvalidName(Exception? cause)
    {
        return new FileManagerException(FileManagerError.InvalidPath, "The archive contains an invalid path.", cause);
    }

    private static FileManagerException Damaged(Exception? cause)
    {
        return new FileManagerException(
            FileManagerError.Unsupported,
            "The file is not a valid zip archive, is damaged or uses an unsupported compression method.",
            cause);
    }

    private static FileManagerException TooManyItems()
    {
        return new FileManagerException(FileManagerError.TooLarge, "The archive contains too many items.");
    }

    private static FileManagerException TooLarge()
    {
        return new FileManagerException(FileManagerError.TooLarge, "The contents of the archive are larger than the extraction limit.");
    }

    private enum UnixFileType
    {
        Unknown = 0,
        Directory = 0x4000,
        Regular = 0x8000,
    }

    private sealed record Item(ZipArchiveEntry Entry, bool IsDirectory);

    private sealed class Extraction(long maxBytes, int maxItems, int maxPathCharacters, OperationProgress? progress)
    {
        private long _bytes;
        private int _items;
        private long _pathCharacters;

        public OperationProgress? Progress { get; } = progress;

        public UnixFileMode FilePermissions { get; } = DefaultPermissions.ForFiles();

        // Under their temporary paths, containing folders first.
        public List<ResolvedPath> Folders { get; } = [];

        public HashSet<string> KnownFolders { get; } = new(StringComparer.Ordinal);

        public void CountItem(ResolvedPath top, ResolvedPath item)
        {
            // A few entries with deeply nested names can ask for many folders.
            _pathCharacters += item.FullPath.Length - top.FullPath.Length;
            if (++_items > maxItems || _pathCharacters > maxPathCharacters)
            {
                throw TooManyItems();
            }
        }

        public void CountBytes(int count)
        {
            _bytes += count;
            if (maxBytes > 0 && _bytes > maxBytes)
            {
                throw TooLarge();
            }
        }
    }
}
