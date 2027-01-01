using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Creates, renames, moves, copies, deletes and receives files inside the configured roots.
/// </summary>
public sealed class FileOperationsService
{
    private const int CopyBufferSize = 128 * 1024;

    /// <summary>
    /// The longest temporary name accepted by common file systems, in bytes.
    /// </summary>
    private const int MaxTemporaryNameBytes = 255;

    private readonly IRootProvider _rootProvider;
    private readonly IPluginSettings _settings;
    private readonly TrashService _trash;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileOperationsService"/> class.
    /// </summary>
    /// <param name="rootProvider">The source of configured roots.</param>
    /// <param name="settings">The plugin settings.</param>
    /// <param name="trash">The trash deleted items go to.</param>
    public FileOperationsService(IRootProvider rootProvider, IPluginSettings settings, TrashService trash)
    {
        _rootProvider = rootProvider;
        _settings = settings;
        _trash = trash;
    }

    /// <summary>
    /// Gets the operation that renames an entry. Tests replace it to simulate separate file systems.
    /// </summary>
    internal Func<string, string, MoveOutcome> Mover { get; init; } = EntryMover.Move;

    /// <summary>
    /// Gets the operation that picks the temporary name of an entry. Tests replace it to provoke collisions.
    /// </summary>
    internal Func<string, string> TemporaryNamer { get; init; } = TemporaryName;

    /// <summary>
    /// Gets a callback invoked after the contents of each file were copied. Tests use it to interfere.
    /// </summary>
    internal Action<ResolvedPath>? ContentsCopied { get; init; }

    /// <summary>
    /// Creates a folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="parentPath">The path of the containing folder relative to the root.</param>
    /// <param name="name">The name of the new folder.</param>
    /// <returns>The new folder.</returns>
    /// <exception cref="FileManagerException">The folder cannot be created.</exception>
    public FileEntry CreateFolder(string rootId, string? parentPath, string name)
    {
        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var parent = PathGuard.Resolve(root, parentPath);
            EntryOperations.RequireDirectory(parent);
            PathGuard.ValidateName(name, PathGuard.IsRoot(parent));

            var folder = parent.Child(name);
            EntryOperations.RequireFree(folder, keepBoth: false);
            EntryOperations.CreateDirectory(folder);
            return EntryFactory.CreateResult(root, parent, name, new KnownEntry(true, false, null, DateTime.UtcNow));
        });
    }

    /// <summary>
    /// Renames a file, folder or link within its folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The path of the entry relative to the root.</param>
    /// <param name="newName">The new name.</param>
    /// <returns>The renamed entry.</returns>
    /// <exception cref="FileManagerException">The entry cannot be renamed.</exception>
    public FileEntry Rename(string rootId, string? path, string newName)
    {
        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var source = PathGuard.ResolveEntry(root, path);
            var parent = ParentOf(source);
            PathGuard.ValidateName(newName, PathGuard.IsRoot(parent));
            var known = KnownEntry.Of(source);

            if (IsCaseChange(source, parent, newName))
            {
                PathGuard.VerifyUnchanged(parent);
                EntryMover.ChangeCase(source.FullPath, parent.Child(newName).FullPath);
            }
            else if (EntryOperations.MoveInto(source, parent, newName, known.IsDirectory, false, Mover) is null)
            {
                throw new FileManagerException(FileManagerError.IoError, "The item cannot be renamed.");
            }

            return EntryFactory.CreateResult(root, parent, newName, known);
        });
    }

    /// <summary>
    /// Moves a file, folder or link into another folder, possibly in another root.
    /// </summary>
    /// <param name="rootId">The identifier of the root containing the entry.</param>
    /// <param name="path">The path of the entry relative to its root.</param>
    /// <param name="destinationRootId">The identifier of the destination root.</param>
    /// <param name="destinationPath">The destination folder path relative to the destination root.</param>
    /// <param name="keepBoth">Whether to pick a free name when the name is taken.</param>
    /// <param name="cancellationToken">Cancels a move that has to copy the data.</param>
    /// <returns>The moved entry.</returns>
    /// <exception cref="FileManagerException">The entry cannot be moved.</exception>
    public Task<TransferResult> MoveAsync(
        string rootId,
        string? path,
        string destinationRootId,
        string? destinationPath,
        bool keepBoth,
        CancellationToken cancellationToken)
    {
        return RunAsync(async () =>
        {
            var destinationRoot = _rootProvider.FindRoot(destinationRootId);
            var (source, known, folder) = PrepareTransfer(rootId, path, destinationRootId, destinationPath);
            var name = Path.GetFileName(source.FullPath);

            var finalName = EntryOperations.MoveInto(source, folder, name, known.IsDirectory, keepBoth, Mover);
            if (finalName is not null)
            {
                return new TransferResult(EntryFactory.CreateResult(destinationRoot, folder, finalName, known), 0);
            }

            var copy = new TreeCopy { IsMove = true };
            finalName = await CopyIntoAsync(source, known, folder, name, keepBoth, copy, cancellationToken).ConfigureAwait(false);
            DeleteCopied(copy);
            return new TransferResult(EntryFactory.CreateResult(destinationRoot, folder, finalName, known), 0);
        });
    }

    /// <summary>
    /// Copies a file or folder into another folder, possibly in another root.
    /// Symbolic links inside a folder are skipped.
    /// </summary>
    /// <param name="rootId">The identifier of the root containing the entry.</param>
    /// <param name="path">The path of the entry relative to its root.</param>
    /// <param name="destinationRootId">The identifier of the destination root.</param>
    /// <param name="destinationPath">The destination folder path relative to the destination root.</param>
    /// <param name="keepBoth">Whether to pick a free name when the name is taken.</param>
    /// <param name="cancellationToken">Cancels the copy and removes what was written.</param>
    /// <returns>The copied entry.</returns>
    /// <exception cref="FileManagerException">The entry cannot be copied.</exception>
    public Task<TransferResult> CopyAsync(
        string rootId,
        string? path,
        string destinationRootId,
        string? destinationPath,
        bool keepBoth,
        CancellationToken cancellationToken)
    {
        return RunAsync(async () =>
        {
            var destinationRoot = _rootProvider.FindRoot(destinationRootId);
            var (source, known, folder) = PrepareTransfer(rootId, path, destinationRootId, destinationPath);
            var copy = new TreeCopy();
            var name = Path.GetFileName(source.FullPath);
            var finalName = await CopyIntoAsync(source, known, folder, name, keepBoth, copy, cancellationToken).ConfigureAwait(false);
            return new TransferResult(EntryFactory.CreateResult(destinationRoot, folder, finalName, known), copy.SkippedLinks);
        });
    }

    /// <summary>
    /// Deletes a file, folder or link. The target of a link is never touched.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The path of the entry relative to the root.</param>
    /// <param name="permanent">Whether to delete for good instead of moving to the trash.</param>
    /// <exception cref="FileManagerException">The entry cannot be deleted.</exception>
    public void Delete(string rootId, string? path, bool permanent)
    {
        if (!permanent)
        {
            _trash.MoveToTrash(rootId, path);
            return;
        }

        FileSystemErrors.Run(() =>
        {
            var entry = PathGuard.ResolveEntry(_rootProvider.FindRoot(rootId), path);
            EntryOperations.RequireAttributes(entry);
            EntryOperations.DeleteTree(entry);
        });
    }

    /// <summary>
    /// Stores an uploaded file. The file appears under its name only once complete.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="folderPath">The path of the destination folder relative to the root.</param>
    /// <param name="name">The file name.</param>
    /// <param name="keepBoth">Whether to pick a free name when the name is taken.</param>
    /// <param name="content">The file contents.</param>
    /// <param name="declaredLength">The size announced by the client, if any.</param>
    /// <param name="cancellationToken">Cancels the upload and removes what was written.</param>
    /// <returns>The stored file.</returns>
    /// <exception cref="FileManagerException">The file cannot be stored or is too large.</exception>
    public Task<FileEntry> UploadAsync(
        string rootId,
        string? folderPath,
        string name,
        bool keepBoth,
        Stream content,
        long? declaredLength,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        return RunAsync(async () =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var folder = PathGuard.Resolve(root, folderPath);
            EntryOperations.RequireDirectory(folder);
            PathGuard.ValidateName(name, PathGuard.IsRoot(folder));

            var limit = _settings.MaxUploadSizeBytes;
            if (limit > 0 && declaredLength > limit)
            {
                throw TooLarge();
            }

            long size = 0;
            var finalName = await StageAsync(
                folder,
                name,
                isDirectory: false,
                keepBoth,
                async staging => size = await ReceiveAsync(content, staging, limit, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            return EntryFactory.CreateResult(root, folder, finalName, new KnownEntry(false, false, size, DateTime.UtcNow));
        });
    }

    private static async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (FileSystemErrors.Translate(ex) is { } translated)
        {
            throw translated;
        }
    }

    private static ResolvedPath ParentOf(ResolvedPath entry)
    {
        var slash = entry.RelativePath.LastIndexOf('/');
        return entry with
        {
            RelativePath = slash < 0 ? string.Empty : entry.RelativePath[..slash],
            FullPath = Path.GetDirectoryName(entry.FullPath)!,
        };
    }

    // On a case-insensitive file system the new name "exists" because it is the
    // entry itself. The folder then contains no entry spelled exactly like it.
    private static bool IsCaseChange(ResolvedPath source, ResolvedPath parent, string newName)
    {
        return string.Equals(Path.GetFileName(source.FullPath), newName, StringComparison.OrdinalIgnoreCase)
            && EntryOperations.FindAttributes(parent.Child(newName).FullPath) is not null
            && !EntryOperations.EnumerateNames(parent).Contains(newName, StringComparer.Ordinal);
    }

    private static FileManagerException TooLarge()
    {
        return new FileManagerException(FileManagerError.TooLarge, "The file is larger than the upload limit.");
    }

    // ".<name>.<random>.part", with the name shortened if needed to fit the file system limit.
    private static string TemporaryName(string name)
    {
        var suffix = "." + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)) + ".part";
        var builder = new StringBuilder(".");
        var available = MaxTemporaryNameBytes - 1 - suffix.Length;
        foreach (var rune in name.EnumerateRunes())
        {
            available -= rune.Utf8SequenceLength;
            if (available < 0)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.Append(suffix).ToString();
    }

    // Returns the number of bytes received.
    private static async Task<long> ReceiveAsync(Stream content, Staging staging, long limit, CancellationToken cancellationToken)
    {
        var output = staging.CreateFile(staging.Path);
        await using (output.ConfigureAwait(false))
        {
            var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                long total = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (limit > 0 && total > limit)
                    {
                        throw TooLarge();
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                BestEffort(() => SafeFile.SetPermissions(output.SafeFileHandle, DefaultFilePermissions));
                output.Flush(flushToDisk: true);
                return total;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    // What a program that asks for no particular permissions would get. The
    // process-wide mask can only be read without changing it through this file.
    private static UnixFileMode DefaultFilePermissions()
    {
        const int ReadWriteForAll = 0b110_110_110;
        const int WriteForGroupAndOthers = 0b000_010_010;
        const string Prefix = "Umask:";

        var mask = WriteForGroupAndOthers;
        if (OperatingSystem.IsLinux())
        {
            var line = File.ReadLines("/proc/self/status").FirstOrDefault(line => line.StartsWith(Prefix, StringComparison.Ordinal));
            if (line is not null)
            {
                mask = Convert.ToInt32(line[Prefix.Length..].Trim(), 8);
            }
        }

        return (UnixFileMode)(ReadWriteForAll & ~mask);
    }

    private static Fingerprint ReadFingerprint(FileStream file)
    {
        return new Fingerprint(RandomAccess.GetLength(file.SafeFileHandle), File.GetLastWriteTimeUtc(file.SafeFileHandle));
    }

    // Some network file systems support neither permissions nor setting times.
    // The contents are what matters.
    private static void BestEffort(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileManagerException)
        {
        }
    }

    // Folders stay private while they are filled. Their permissions come last,
    // from the innermost outwards, because they may forbid the server any change.
    private static void ApplyFolderPermissions(TreeCopy copy, ResolvedPath staging, ResolvedPath final)
    {
        foreach (var (folder, permissions) in copy.Folders)
        {
            var published = folder with { FullPath = final.FullPath + folder.FullPath[staging.FullPath.Length..] };
            BestEffort(() => SafeFile.SetFolderPermissions(published, permissions));
        }
    }

    // Deletes exactly what was copied. Files that changed since, and anything
    // that appeared during the copy, are left in place instead of being lost.
    private static void DeleteCopied(TreeCopy copy)
    {
        Exception? failure = null;
        var complete = true;
        string? verifiedFolder = null;
        foreach (var (entry, fingerprint) in copy.Visited)
        {
            try
            {
                var folder = Path.GetDirectoryName(entry.FullPath);
                if (!string.Equals(folder, verifiedFolder, StringComparison.Ordinal))
                {
                    verifiedFolder = null;
                    PathGuard.VerifyParentUnchanged(entry);
                    verifiedFolder = folder;
                }

                var attributes = EntryOperations.RequireAttributes(entry);
                if (IsUnchanged(entry, attributes, fingerprint))
                {
                    EntryOperations.DeleteInVerifiedFolder(entry, attributes);
                }
                else
                {
                    complete = false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileManagerException)
            {
                complete = false;
                failure ??= ex;
            }
        }

        if (!complete)
        {
            throw new FileManagerException(
                FileManagerError.IoError,
                "The item was copied to the destination, but the original could not be removed completely.",
                failure);
        }
    }

    private static bool IsUnchanged(ResolvedPath entry, FileAttributes attributes, Fingerprint? fingerprint)
    {
        if (fingerprint is null || attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return false;
        }

        if (attributes.HasFlag(FileAttributes.Directory))
        {
            // Deleting a folder that is not empty fails by itself.
            return fingerprint == Fingerprint.Folder;
        }

        var info = new FileInfo(entry.FullPath);
        return fingerprint == new Fingerprint(info.Length, info.LastWriteTimeUtc);
    }

    private async Task CopyTreeAsync(
        ResolvedPath source,
        ResolvedPath target,
        int depth,
        Staging staging,
        TreeCopy copy,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var attributes = EntryOperations.RequireAttributes(source);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            if (copy.IsMove)
            {
                throw new FileManagerException(
                    FileManagerError.InvalidPath,
                    "This folder contains symbolic links and cannot be moved to another file system. Copy it instead.");
            }

            copy.SkippedLinks++;
        }
        else if (attributes.HasFlag(FileAttributes.Directory))
        {
            EntryOperations.RequireDepth(depth);

            // Created before listing the source, so that it shows up in the list
            // if both are the same folder reached through different mounts.
            staging.CreateFolder(target);
            var names = EntryOperations.EnumerateNames(source);
            if (names.Contains(Path.GetFileName(staging.Path.FullPath), StringComparer.Ordinal))
            {
                throw IntoItself();
            }

            foreach (var name in names)
            {
                await CopyTreeAsync(source.Child(name), target.Child(name), depth + 1, staging, copy, cancellationToken).ConfigureAwait(false);
            }

            if (!OperatingSystem.IsWindows())
            {
                copy.Folders.Add((target, File.GetUnixFileMode(source.FullPath)));
            }

            copy.Visited.Add((source, Fingerprint.Folder));
        }
        else
        {
            copy.Visited.Add((source, await CopyFileAsync(source, target, staging, cancellationToken).ConfigureAwait(false)));
        }
    }

    // Returns null if the source changed while it was being copied.
    private async Task<Fingerprint?> CopyFileAsync(
        ResolvedPath source,
        ResolvedPath target,
        Staging staging,
        CancellationToken cancellationToken)
    {
        var input = SafeFile.OpenRead(source);
        await using (input.ConfigureAwait(false))
        {
            var before = ReadFingerprint(input);
            var output = staging.CreateFile(target);
            await using (output.ConfigureAwait(false))
            {
                await input.CopyToAsync(output, CopyBufferSize, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                ContentsCopied?.Invoke(source);

                // The file was private until now. It gets the permissions of the
                // original, never wider ones.
                BestEffort(() => SafeFile.CopyPermissions(input.SafeFileHandle, output.SafeFileHandle));
                BestEffort(() => File.SetLastWriteTimeUtc(output.SafeFileHandle, before.Modified));
                output.Flush(flushToDisk: true);
            }

            return ReadFingerprint(input) == before ? before : null;
        }
    }

    private (ResolvedPath Source, KnownEntry Known, ResolvedPath Folder) PrepareTransfer(
        string rootId,
        string? path,
        string destinationRootId,
        string? destinationPath)
    {
        var source = PathGuard.ResolveEntry(_rootProvider.FindRoot(rootId), path);
        var known = KnownEntry.Of(source);
        var folder = PathGuard.Resolve(_rootProvider.FindRoot(destinationRootId), destinationPath);
        EntryOperations.RequireDirectory(folder);
        if (PathGuard.IsRoot(folder))
        {
            PathGuard.RejectTrashName(Path.GetFileName(source.FullPath));
        }

        if (known.IsDirectory
            && PathGuard.IsWithin(HandlePath.OfEntry(source.FullPath), HandlePath.OfEntry(folder.FullPath)))
        {
            throw IntoItself();
        }

        return (source, known, folder);
    }

    private async Task<string> CopyIntoAsync(
        ResolvedPath source,
        KnownEntry known,
        ResolvedPath folder,
        string name,
        bool keepBoth,
        TreeCopy copy,
        CancellationToken cancellationToken)
    {
        if (known.IsLink)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "Symbolic links cannot be copied.");
        }

        var stagingPath = folder;
        var finalName = await StageAsync(
            folder,
            name,
            known.IsDirectory,
            keepBoth,
            staging =>
            {
                stagingPath = staging.Path;
                return CopyTreeAsync(source, staging.Path, 0, staging, copy, cancellationToken);
            }).ConfigureAwait(false);
        ApplyFolderPermissions(copy, stagingPath, folder.Child(finalName));
        return finalName;
    }

    // Writes under a temporary name in the destination folder, then renames. An
    // incomplete result is never visible under the final name, and a failure
    // never removes anything but the temporary entry.
    private async Task<string> StageAsync(
        ResolvedPath folder,
        string name,
        bool isDirectory,
        bool keepBoth,
        Func<Staging, Task> write)
    {
        EntryOperations.RequireFree(folder.Child(name), keepBoth);
        var staging = new Staging(folder.Child(TemporaryNamer(name)));
        try
        {
            await write(staging).ConfigureAwait(false);

            // Same folder, so never a different file system.
            return EntryOperations.MoveInto(staging.Path, folder, name, isDirectory, keepBoth, EntryMover.Move)
                ?? throw new FileManagerException(FileManagerError.IoError, "The item cannot be stored.");
        }
        catch
        {
            // The error that caused the cleanup is the one worth reporting.
            if (!staging.BelongsToSomeoneElse)
            {
                BestEffort(() => EntryOperations.DeleteTree(staging.Path));
            }

            throw;
        }
    }

    private static FileManagerException IntoItself()
    {
        return new FileManagerException(FileManagerError.InvalidPath, "A folder cannot be moved or copied into itself.");
    }

    /// <summary>
    /// The state of a file that tells whether its contents changed.
    /// </summary>
    private sealed record Fingerprint(long Length, DateTime Modified)
    {
        public static readonly Fingerprint Folder = new(-1, default);
    }

    /// <summary>
    /// The temporary entry an operation writes to.
    /// </summary>
    private sealed class Staging(ResolvedPath path)
    {
        public ResolvedPath Path { get; } = path;

        /// <summary>
        /// Gets a value indicating whether the temporary name was already taken, so it must not be cleaned up.
        /// </summary>
        public bool BelongsToSomeoneElse { get; private set; }

        public FileStream CreateFile(ResolvedPath target)
        {
            return Create(target, () => SafeFile.CreateNew(target));
        }

        public void CreateFolder(ResolvedPath target)
        {
            Create(target, () =>
            {
                EntryOperations.CreatePrivateDirectory(target);
                return true;
            });
        }

        private T Create<T>(ResolvedPath target, Func<T> create)
        {
            try
            {
                return create();
            }
            catch (FileManagerException ex) when (ex.Error == FileManagerError.AlreadyExists && target == Path)
            {
                BelongsToSomeoneElse = true;
                throw;
            }
        }
    }

    private sealed class TreeCopy
    {
        /// <summary>
        /// Gets a value indicating whether the source is deleted afterwards, which
        /// rules out skipping anything.
        /// </summary>
        public bool IsMove { get; init; }

        public int SkippedLinks { get; set; }

        // The entries that were copied, children before the folder that contains
        // them. No fingerprint means the file changed meanwhile.
        public List<(ResolvedPath Entry, Fingerprint? Fingerprint)> Visited { get; } = [];

        // The created folders with the permissions they should get, in the same order.
        public List<(ResolvedPath Folder, UnixFileMode Permissions)> Folders { get; } = [];
    }
}
