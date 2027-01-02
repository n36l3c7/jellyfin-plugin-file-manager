using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Finds files and folders by name. Symbolic links are listed but never followed.
/// </summary>
public sealed class SearchService
{
    /// <summary>
    /// The number of entries returned if the client does not ask for a particular number.
    /// </summary>
    public const int DefaultLimit = 200;

    /// <summary>
    /// The largest number of entries a client can ask for.
    /// </summary>
    internal const int MaxLimit = 1000;

    /// <summary>
    /// How long a search may take before it returns what it has found.
    /// </summary>
    internal static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(15);

    private const int MaxQueryLength = 255;
    private const int MaxPendingCharacters = 8_000_000;

    private readonly IRootProvider _rootProvider;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchService"/> class.
    /// </summary>
    /// <param name="rootProvider">The source of configured roots.</param>
    /// <param name="timeProvider">The clock that limits the duration of a search.</param>
    public SearchService(IRootProvider rootProvider, TimeProvider timeProvider)
    {
        _rootProvider = rootProvider;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Gets the largest total path length of the folders waiting to be searched,
    /// which bounds the memory a search takes. Tests lower it.
    /// </summary>
    internal int PendingCharacterLimit { get; init; } = MaxPendingCharacters;

    /// <summary>
    /// Searches a folder and everything below it, level by level.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The path of the folder relative to the root.</param>
    /// <param name="query">The text an entry name has to contain, ignoring case.</param>
    /// <param name="limit">The largest number of entries to return, up to 1000.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>The matching entries.</returns>
    /// <exception cref="FileManagerException">The folder cannot be searched or the query is not valid.</exception>
    public SearchResult Search(string rootId, string? relativePath, string? query, int limit, CancellationToken cancellationToken)
    {
        var text = query?.Trim() ?? string.Empty;
        if (text.Length is 0 or > MaxQueryLength)
        {
            throw new FileManagerException(FileManagerError.InvalidName, "The search text must have between 1 and 255 characters.");
        }

        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var start = PathGuard.Resolve(root, relativePath);
            EntryOperations.RequireDirectory(start);

            var (entries, truncated) = Search(
                start,
                text,
                Math.Clamp(limit, 1, MaxLimit),
                (folder, info) => EntryFactory.Create(root, folder.RelativePath, info),
                cancellationToken);
            return new SearchResult(start.RootId, start.RelativePath, text, entries, truncated);
        });
    }

    private (List<FileEntry> Entries, bool Truncated) Search(
        ResolvedPath start,
        string text,
        int limit,
        Func<ResolvedPath, FileSystemInfo, FileEntry> describe,
        CancellationToken cancellationToken)
    {
        var started = _timeProvider.GetTimestamp();
        var entries = new List<FileEntry>();
        var incomplete = false;
        long pendingCharacters = 0;

        // Siblings share the path of their parent until their turn comes.
        var pending = new Queue<(ResolvedPath Parent, string? Name, int Depth)>();
        pending.Enqueue((start, null, 0));
        while (pending.TryDequeue(out var next))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsOutOfTime(started))
            {
                return (entries, true);
            }

            var depth = next.Depth;
            var folder = next.Parent;
            if (next.Name is not null)
            {
                folder = folder.Child(next.Name);
                pendingCharacters -= folder.FullPath.Length;
            }

            try
            {
                var isRoot = PathGuard.IsRoot(folder);
                PathGuard.VerifyUnchanged(folder);
                foreach (var info in new DirectoryInfo(folder.FullPath).EnumerateFileSystemInfos("*", EntryOperations.EnumerateEverything))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsOutOfTime(started))
                    {
                        return (entries, true);
                    }

                    if (isRoot && PathGuard.IsInTrash(folder.Child(info.Name)))
                    {
                        continue;
                    }

                    if (info.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    {
                        if (entries.Count == limit)
                        {
                            return (entries, true);
                        }

                        entries.Add(describe(folder, info));
                    }

                    if (!EntryOperations.IsRealDirectory(info.Attributes))
                    {
                        continue;
                    }

                    var characters = folder.FullPath.Length + 1 + info.Name.Length;
                    if (depth + 1 < EntryOperations.MaxDepth && pendingCharacters + characters <= PendingCharacterLimit)
                    {
                        pendingCharacters += characters;
                        pending.Enqueue((folder, info.Name, depth + 1));
                    }
                    else
                    {
                        incomplete = true;
                    }
                }
            }
            catch (Exception ex) when (depth > 0 && ex is (IOException or UnauthorizedAccessException or FileManagerException))
            {
                // Unreadable, removed or replaced meanwhile. The other folders still count.
            }
        }

        return (entries, incomplete);
    }

    private bool IsOutOfTime(long started)
    {
        return _timeProvider.GetElapsedTime(started) >= TimeBudget;
    }
}
