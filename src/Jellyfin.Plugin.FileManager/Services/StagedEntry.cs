using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// The temporary entry an operation writes to before the result gets its final name.
/// </summary>
internal sealed class StagedEntry
{
    // What was written, as paths below the temporary one with the sizes of files.
    private readonly List<(string Path, long? Length)> _written = [];
    private bool _belongsToSomeoneElse;

    private StagedEntry(ResolvedPath path)
    {
        Path = path;
    }

    /// <summary>
    /// Gets the temporary path, in the same folder as the final one.
    /// </summary>
    internal ResolvedPath Path { get; }

    /// <summary>
    /// Writes under a temporary name in the destination folder, then renames. An
    /// incomplete result is never visible under the final name, and a failure
    /// never removes anything but the temporary entry.
    /// </summary>
    /// <param name="folder">The destination folder.</param>
    /// <param name="name">The wanted name.</param>
    /// <param name="isDirectory">Whether to number the name like a folder, ignoring extensions.</param>
    /// <param name="keepBoth">Whether to pick a free name when the name is taken.</param>
    /// <param name="temporaryNamer">Picks the temporary name.</param>
    /// <param name="write">Creates the temporary entry and its contents.</param>
    /// <returns>The final name.</returns>
    /// <exception cref="FileManagerException">The name is taken or the entry cannot be stored.</exception>
    internal static async Task<string> WriteAsync(
        ResolvedPath folder,
        string name,
        bool isDirectory,
        bool keepBoth,
        Func<string, string> temporaryNamer,
        Func<StagedEntry, Task> write)
    {
        EntryOperations.RequireFree(folder.Child(name), keepBoth);
        var staging = new StagedEntry(folder.Child(temporaryNamer(name)));
        try
        {
            await write(staging).ConfigureAwait(false);
            staging.RequireComplete();

            // Same folder, so never a different file system.
            return EntryOperations.MoveInto(staging.Path, folder, name, isDirectory, keepBoth, EntryMover.Move)
                ?? throw new FileManagerException(FileManagerError.IoError, "The item cannot be stored.");
        }
        catch
        {
            // The error that caused the cleanup is the one worth reporting.
            if (!staging._belongsToSomeoneElse)
            {
                EntryOperations.BestEffort(() => EntryOperations.DeleteTree(staging.Path));
            }

            throw;
        }
    }

    /// <summary>
    /// Sets the permissions of staged folders after they were published. Folders
    /// stay private while they are filled. Their permissions come last, from the
    /// innermost outwards, because they may forbid the server any change.
    /// </summary>
    /// <param name="folders">The folders under their temporary paths, innermost first, with their permissions.</param>
    /// <param name="staging">The temporary path.</param>
    /// <param name="final">The final path.</param>
    internal static void ApplyFolderPermissions(
        IEnumerable<(ResolvedPath Folder, UnixFileMode Permissions)> folders,
        ResolvedPath staging,
        ResolvedPath final)
    {
        foreach (var (folder, permissions) in folders)
        {
            var published = folder with { FullPath = final.FullPath + folder.FullPath[staging.FullPath.Length..] };
            EntryOperations.BestEffort(() => SafeFile.SetFolderPermissions(published, permissions));
        }
    }

    /// <summary>
    /// Creates a file at the temporary path or below it. Once it is complete, it
    /// has to be reported with <see cref="FileWritten"/>.
    /// </summary>
    /// <param name="target">The file to create.</param>
    /// <returns>The open file.</returns>
    internal FileStream CreateFile(ResolvedPath target)
    {
        return Create(target, () => SafeFile.CreateNew(target));
    }

    /// <summary>
    /// Records that a file is complete.
    /// </summary>
    /// <param name="target">The file.</param>
    /// <param name="length">The number of bytes written.</param>
    internal void FileWritten(ResolvedPath target, long length)
    {
        _written.Add((Below(target), length));
    }

    /// <summary>
    /// Creates a private folder at the temporary path or below it.
    /// </summary>
    /// <param name="target">The folder to create.</param>
    internal void CreateFolder(ResolvedPath target)
    {
        Create(target, () =>
        {
            EntryOperations.CreatePrivateDirectory(target);
            return true;
        });
        _written.Add((Below(target), null));
    }

    // Another program may have deleted or moved something in the meantime. What
    // gets the final name has to be complete, all the more if the original is
    // deleted afterwards.
    private void RequireComplete()
    {
        PathGuard.VerifyUnchanged(Path);
        if (!_written.TrueForAll(item => EntryOperations.Holds(Path.FullPath + item.Path, item.Length)))
        {
            throw new FileManagerException(
                FileManagerError.IoError,
                "Part of the result was removed or changed by another program before it was complete.");
        }
    }

    private string Below(ResolvedPath target)
    {
        return target.FullPath[Path.FullPath.Length..];
    }

    // If the temporary name was already taken, it must not be cleaned up.
    private T Create<T>(ResolvedPath target, Func<T> create)
    {
        try
        {
            return create();
        }
        catch (FileManagerException ex) when (ex.Error == FileManagerError.AlreadyExists && target == Path)
        {
            _belongsToSomeoneElse = true;
            throw;
        }
    }
}
