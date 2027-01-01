using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Keeps deleted items in a reserved folder of their root until they are restored or purged.
/// Each item is a folder named after its identifier, holding the item and its metadata.
/// </summary>
public sealed partial class TrashService
{
    private const string ContentName = "content";
    private const string MetadataName = "meta.json";
    private const int IdLength = 32;
    private const int MaxMetadataBytes = 64 * 1024;

    private readonly IRootProvider _rootProvider;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TrashService> _logger;

    // An item consists of several files, so operations on items must not overlap.
    private readonly Lock _gate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="TrashService"/> class.
    /// </summary>
    /// <param name="rootProvider">The source of configured roots.</param>
    /// <param name="timeProvider">The clock used for deletion times.</param>
    /// <param name="logger">The logger.</param>
    public TrashService(IRootProvider rootProvider, TimeProvider timeProvider, ILogger<TrashService> logger)
    {
        _rootProvider = rootProvider;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Gets the operation that renames an entry. Tests replace it to simulate separate file systems.
    /// </summary>
    internal Func<string, string, MoveOutcome> Mover { get; init; } = EntryMover.Move;

    /// <summary>
    /// Moves a file, folder or link to the trash of its root.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The path of the entry relative to the root.</param>
    /// <returns>The item in the trash.</returns>
    /// <exception cref="FileManagerException">The entry cannot be moved to the trash.</exception>
    public TrashItem MoveToTrash(string rootId, string? path)
    {
        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var entry = PathGuard.ResolveEntry(root, path);
            var attributes = EntryOperations.RequireAttributes(entry);
            var isFile = (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
            var metadata = new Metadata
            {
                Name = entry.RelativePath[(entry.RelativePath.LastIndexOf('/') + 1)..],
                OriginalPath = entry.RelativePath,
                IsDirectory = EntryOperations.IsRealDirectory(attributes),
                Size = isFile ? new FileInfo(entry.FullPath).Length : null,
                Deleted = _timeProvider.GetUtcNow(),
            };

            lock (_gate)
            {
                return Store(root, entry, metadata);
            }
        });
    }

    /// <summary>
    /// Lists the trash of a root, most recently deleted first. Anything in the
    /// trash folder that is not a complete item is left out.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <returns>The items.</returns>
    /// <exception cref="FileManagerException">The trash cannot be read.</exception>
    public IReadOnlyList<TrashItem> List(string rootId)
    {
        return FileSystemErrors.Run(() => ListItems(_rootProvider.FindRoot(rootId)));
    }

    /// <summary>
    /// Moves an item back to where it was deleted from, recreating missing folders.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="id">The item identifier.</param>
    /// <param name="keepBoth">Whether to pick a free name when the original name is taken.</param>
    /// <returns>The restored entry.</returns>
    /// <exception cref="FileManagerException">The item cannot be restored.</exception>
    public FileEntry Restore(string rootId, string id, bool keepBoth)
    {
        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            lock (_gate)
            {
                var folder = FindItemFolder(root, id);
                var item = ReadItem(folder, id) ?? throw ItemNotFound();
                var content = folder.Child(ContentName);

                // The metadata is a file on a shared volume, so the path in it
                // gets the same treatment as one sent by a client.
                var original = PathGuard.ResolveEntry(root, item.OriginalPath);
                var slash = original.RelativePath.LastIndexOf('/');
                var parentPath = slash < 0 ? string.Empty : original.RelativePath[..slash];
                var parent = EnsureFolder(root, parentPath);
                var name = original.RelativePath[(slash + 1)..];
                var known = KnownEntry.Of(content);

                var finalName = EntryOperations.MoveInto(content, parent, name, known.IsDirectory, keepBoth, Mover)
                    ?? throw new FileManagerException(
                        FileManagerError.TrashUnavailable,
                        "The original folder is now on another file system. The item cannot be restored there.");
                TryDeleteItemFolder(folder);
                return EntryFactory.CreateResult(root, parent, finalName, known);
            }
        });
    }

    /// <summary>
    /// Permanently deletes one item.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="id">The item identifier.</param>
    /// <exception cref="FileManagerException">The item does not exist or cannot be deleted.</exception>
    public void Purge(string rootId, string id)
    {
        FileSystemErrors.Run(() => Purge(_rootProvider.FindRoot(rootId), id));
    }

    /// <summary>
    /// Permanently deletes every item in the trash of a root, including items with
    /// damaged metadata. Files the plugin did not put there are left alone.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <exception cref="FileManagerException">At least one item could not be deleted. The others are gone.</exception>
    public void Empty(string rootId)
    {
        FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            FileManagerException? failure = null;
            foreach (var id in ItemIds(PathGuard.ResolveTrash(root)))
            {
                failure = TryPurge(root, id) ?? failure;
            }

            if (failure is not null)
            {
                throw failure;
            }
        });
    }

    /// <summary>
    /// Permanently deletes the items of every available root that were deleted long enough ago.
    /// Failures are logged and do not stop the purge.
    /// </summary>
    /// <param name="retention">How long items are kept.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The number of items deleted.</returns>
    public int PurgeExpired(TimeSpan retention, DateTimeOffset now)
    {
        var purged = 0;
        foreach (var root in _rootProvider.GetRoots().Where(root => !string.IsNullOrWhiteSpace(root.Id)))
        {
            IReadOnlyList<TrashItem> items;
            try
            {
                items = FileSystemErrors.Run(() => ListItems(root));
            }
            catch (FileManagerException ex)
            {
                LogRootSkipped(ex, root.Id);
                continue;
            }

            purged += items.Count(item => now - item.Deleted >= retention && TryPurge(root, item.Id) is null);
        }

        return purged;
    }

    private static List<TrashItem> ListItems(RootFolder root)
    {
        var trash = PathGuard.ResolveTrash(root);
        return ItemIds(trash)
            .Select(id => ReadItem(trash.Child(id), id))
            .OfType<TrashItem>()
            .OrderByDescending(item => item.Deleted)
            .ToList();
    }

    private static IEnumerable<string> ItemIds(ResolvedPath trash)
    {
        return Directory.Exists(trash.FullPath)
            ? EntryOperations.EnumerateNames(trash).Where(name => IsValidId(name) && IsItemFolder(trash.Child(name)))
            : [];
    }

    private static bool IsValidId(string? id)
    {
        return id is { Length: IdLength } && id.All(char.IsAsciiHexDigitLower);
    }

    private static bool IsItemFolder(ResolvedPath folder)
    {
        return EntryOperations.FindAttributes(folder.FullPath) is { } attributes && EntryOperations.IsRealDirectory(attributes);
    }

    private static FileManagerException ItemNotFound()
    {
        return new FileManagerException(FileManagerError.NotFound, "The item is not in the trash.");
    }

    private static ResolvedPath FindItemFolder(RootFolder root, string id)
    {
        if (!IsValidId(id))
        {
            throw ItemNotFound();
        }

        var folder = PathGuard.ResolveTrash(root).Child(id);
        return IsItemFolder(folder) ? folder : throw ItemNotFound();
    }

    // Returns null for anything that is not a complete, well-formed item.
    private static TrashItem? ReadItem(ResolvedPath folder, string id)
    {
        try
        {
            if (EntryOperations.FindAttributes(folder.Child(ContentName).FullPath) is null)
            {
                return null;
            }

            using var stream = SafeFile.OpenRead(folder.Child(MetadataName));
            var buffer = new byte[MaxMetadataBytes + 1];
            var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (length > MaxMetadataBytes)
            {
                return null;
            }

            var metadata = JsonSerializer.Deserialize<Metadata>(buffer.AsSpan(0, length));
            return string.IsNullOrEmpty(metadata?.Name) || string.IsNullOrEmpty(metadata.OriginalPath)
                ? null
                : new TrashItem(id, metadata.Name, metadata.OriginalPath, metadata.IsDirectory, metadata.Size, metadata.Deleted);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FileManagerException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Resolves a folder one level at a time, creating the missing levels.
    private static ResolvedPath EnsureFolder(RootFolder root, string relativePath)
    {
        var folder = PathGuard.Resolve(root, null);
        var walked = string.Empty;
        foreach (var segment in relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            walked = walked.Length == 0 ? segment : walked + "/" + segment;
            folder = PathGuard.Resolve(root, walked);
            if (EntryOperations.FindAttributes(folder.FullPath) is null)
            {
                EntryOperations.CreateDirectory(folder);
            }

            EntryOperations.RequireDirectory(folder);
        }

        return folder;
    }

    private static void DeleteItemFolder(ResolvedPath folder)
    {
        // The metadata goes last: if deleting the content fails halfway, the item
        // stays listed and can be purged again.
        EntryOperations.DeleteTree(folder.Child(ContentName));
        EntryOperations.DeleteTree(folder);
    }

    private TrashItem Store(RootFolder root, ResolvedPath entry, Metadata metadata)
    {
        var trash = PathGuard.ResolveTrash(root);
        EntryOperations.CreateDirectory(trash);

        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(IdLength / 2));
        var folder = trash.Child(id);
        EntryOperations.CreateDirectory(folder);
        try
        {
            using (var stream = SafeFile.CreateNew(folder.Child(MetadataName)))
            {
                JsonSerializer.Serialize(stream, metadata);
            }

            if (EntryOperations.MoveInto(entry, folder, ContentName, isDirectory: true, keepBoth: false, Mover) is null)
            {
                throw new FileManagerException(
                    FileManagerError.TrashUnavailable,
                    "This item cannot be moved to the trash. Delete it permanently instead.");
            }
        }
        catch
        {
            TryDeleteItemFolder(folder);
            throw;
        }

        return new TrashItem(id, metadata.Name, metadata.OriginalPath, metadata.IsDirectory, metadata.Size, metadata.Deleted);
    }

    private void TryDeleteItemFolder(ResolvedPath folder)
    {
        try
        {
            // Not recursive below the metadata, so content is never lost here.
            var metadata = folder.Child(MetadataName);
            if (EntryOperations.FindAttributes(metadata.FullPath) is { } attributes)
            {
                EntryOperations.DeleteSingle(metadata, attributes);
            }

            EntryOperations.DeleteSingle(folder, FileAttributes.Directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileManagerException)
        {
            // An item without content is never listed.
            LogLeftover(ex, folder.FullPath);
        }
    }

    private void Purge(RootFolder root, string id)
    {
        lock (_gate)
        {
            DeleteItemFolder(FindItemFolder(root, id));
        }
    }

    private FileManagerException? TryPurge(RootFolder root, string id)
    {
        try
        {
            FileSystemErrors.Run(() => Purge(root, id));
            return null;
        }
        catch (FileManagerException ex)
        {
            LogPurgeFailed(ex, id, root.Id);
            return ex;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping the trash of root {RootId}")]
    private partial void LogRootSkipped(Exception exception, string rootId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not remove the leftover trash folder {Folder}")]
    private partial void LogLeftover(Exception exception, string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not purge trash item {Id} of root {RootId}")]
    private partial void LogPurgeFailed(Exception exception, string id, string rootId);

    private sealed class Metadata
    {
        public required string Name { get; init; }

        public required string OriginalPath { get; init; }

        public required bool IsDirectory { get; init; }

        public long? Size { get; init; }

        public required DateTimeOffset Deleted { get; init; }
    }
}
