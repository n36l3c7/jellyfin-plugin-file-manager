using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Building blocks shared by the services that change files. None of them follows
/// a symbolic link, and each checks the containing folders again right before acting.
/// </summary>
internal static class EntryOperations
{
    /// <summary>
    /// Enumeration that hides nothing and fails on unreadable folders.
    /// </summary>
    internal static readonly EnumerationOptions EnumerateEverything = new()
    {
        AttributesToSkip = FileAttributes.None,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
    };

    /// <summary>
    /// The number of nested folders a recursive operation goes through before giving up.
    /// </summary>
    internal const int MaxDepth = 256;

    private const int MaxNameAttempts = 10000;

    /// <summary>
    /// How often an emptied folder is tried again, and how long to wait in between.
    /// </summary>
    private const int MaxRemovalRetries = 15;

    private static readonly TimeSpan RemovalRetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// The longest temporary name accepted by common file systems, in bytes.
    /// </summary>
    private const int MaxTemporaryNameBytes = 255;

    /// <summary>
    /// Reads the attributes of an entry without following it.
    /// </summary>
    /// <param name="path">The absolute path.</param>
    /// <returns>The attributes, or null if nothing exists at the path.</returns>
    internal static FileAttributes? FindAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the attributes of an entry that must exist.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The attributes.</returns>
    /// <exception cref="FileManagerException">Nothing exists at the path.</exception>
    internal static FileAttributes RequireAttributes(ResolvedPath entry)
    {
        return FindAttributes(entry.FullPath)
            ?? throw new FileManagerException(FileManagerError.NotFound, "The item does not exist.");
    }

    /// <summary>
    /// Checks that a path is an existing folder.
    /// </summary>
    /// <param name="path">The path to check.</param>
    /// <exception cref="FileManagerException">The path is missing or not a folder.</exception>
    internal static void RequireDirectory(ResolvedPath path)
    {
        if (!Directory.Exists(path.FullPath))
        {
            throw File.Exists(path.FullPath)
                ? new FileManagerException(FileManagerError.NotADirectory, "The path is not a folder.")
                : new FileManagerException(FileManagerError.NotFound, "The folder does not exist.");
        }
    }

    /// <summary>
    /// Checks that a path is an existing file.
    /// </summary>
    /// <param name="path">The path to check.</param>
    /// <exception cref="FileManagerException">The path is missing or a folder.</exception>
    internal static void RequireFile(ResolvedPath path)
    {
        if (!File.Exists(path.FullPath))
        {
            throw Directory.Exists(path.FullPath)
                ? new FileManagerException(FileManagerError.NotAFile, "The path is not a file.")
                : new FileManagerException(FileManagerError.NotFound, "The file does not exist.");
        }
    }

    /// <summary>
    /// Picks the name an entry has while it is incomplete: ".NAME.RANDOM.part",
    /// with the name shortened if needed to fit the file system limit.
    /// </summary>
    /// <param name="name">The final name.</param>
    /// <returns>The temporary name.</returns>
    internal static string TemporaryName(string name)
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

    /// <summary>
    /// Checks whether attributes describe a folder rather than a file or a link.
    /// </summary>
    /// <param name="attributes">The attributes.</param>
    /// <returns><c>true</c> for a real folder.</returns>
    internal static bool IsRealDirectory(FileAttributes attributes)
    {
        return attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    /// <summary>
    /// Creates a folder whose parent exists.
    /// </summary>
    /// <param name="folder">The folder to create.</param>
    /// <exception cref="FileManagerException">Something already exists at the path.</exception>
    internal static void CreateDirectory(ResolvedPath folder)
    {
        PathGuard.VerifyParentUnchanged(folder);
        NewFolder.Create(folder.FullPath, isPrivate: false);
        PathGuard.VerifyUnchanged(folder);
    }

    /// <summary>
    /// Creates a folder whose parent exists, unless it is already there.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <exception cref="FileManagerException">The name belongs to something else.</exception>
    internal static void EnsureDirectory(ResolvedPath folder)
    {
        if (FindAttributes(folder.FullPath) is null)
        {
            try
            {
                CreateDirectory(folder);
            }
            catch (FileManagerException ex) when (ex.Error == FileManagerError.AlreadyExists)
            {
                // Somebody else was faster.
            }
        }

        PathGuard.VerifyUnchanged(folder);
        RequireDirectory(folder);
    }

    /// <summary>
    /// Creates a folder that, on Unix, only the server user can access.
    /// </summary>
    /// <param name="folder">The folder to create.</param>
    /// <exception cref="FileManagerException">Something already exists at the path.</exception>
    internal static void CreatePrivateDirectory(ResolvedPath folder)
    {
        PathGuard.VerifyParentUnchanged(folder);
        NewFolder.Create(folder.FullPath, isPrivate: true);
        PathGuard.VerifyLastComponent(folder);
    }

    /// <summary>
    /// Checks whether a path holds what was written there. Links are not followed.
    /// </summary>
    /// <param name="path">The absolute path. The caller checks the folder containing it.</param>
    /// <param name="length">The size of the file, or null for a folder.</param>
    /// <returns><c>true</c> if a file of this size or a folder exists at the path.</returns>
    internal static bool Holds(string path, long? length)
    {
        if (FindAttributes(path) is not { } attributes)
        {
            return false;
        }

        if (length is null)
        {
            return IsRealDirectory(attributes);
        }

        try
        {
            return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
                && new FileInfo(path).Length == length;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Fails when a recursive operation reached a folder nested too deeply.
    /// </summary>
    /// <param name="depth">The number of folders above it in the tree.</param>
    internal static void RequireDepth(int depth)
    {
        if (depth >= MaxDepth)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "The folder tree is too deep.");
        }
    }

    /// <summary>
    /// Renames an entry into a folder, never replacing anything.
    /// </summary>
    /// <param name="source">The entry to move.</param>
    /// <param name="folder">The destination folder.</param>
    /// <param name="name">The wanted name.</param>
    /// <param name="isDirectory">Whether to number the name like a folder, ignoring extensions.</param>
    /// <param name="keepBoth">Whether to pick a free name instead of failing on a conflict.</param>
    /// <param name="move">The rename operation.</param>
    /// <returns>The final name, or null if the folder is on another file system.</returns>
    /// <exception cref="FileManagerException">The name is taken and <paramref name="keepBoth"/> is false.</exception>
    internal static string? MoveInto(
        ResolvedPath source,
        ResolvedPath folder,
        string name,
        bool isDirectory,
        bool keepBoth,
        Func<string, string, MoveOutcome> move)
    {
        for (var attempt = 0; attempt < (keepBoth ? MaxNameAttempts : 1); attempt++)
        {
            var candidate = NumberedName(name, isDirectory, attempt);
            var target = Path.Combine(folder.FullPath, candidate);
            if (FindAttributes(target) is not null)
            {
                continue;
            }

            PathGuard.VerifyParentUnchanged(source);
            PathGuard.VerifyUnchanged(folder);
            switch (move(source.FullPath, target))
            {
                case MoveOutcome.Moved:
                    return candidate;
                case MoveOutcome.DifferentFileSystem:
                    return null;
            }
        }

        throw AlreadyExists();
    }

    /// <summary>
    /// Fails early when a name is taken and no other may be picked.
    /// </summary>
    /// <param name="target">The wanted path.</param>
    /// <param name="keepBoth">Whether another name may be picked.</param>
    internal static void RequireFree(ResolvedPath target, bool keepBoth)
    {
        if (!keepBoth && FindAttributes(target.FullPath) is not null)
        {
            throw AlreadyExists();
        }
    }

    /// <summary>
    /// Permanently deletes an entry. Links are removed, never their targets.
    /// Does nothing if the entry is already gone.
    /// </summary>
    /// <param name="entry">The entry to delete.</param>
    internal static void DeleteTree(ResolvedPath entry)
    {
        PathGuard.VerifyParentUnchanged(entry);
        DeleteTree(entry, 0);
    }

    /// <summary>
    /// Permanently deletes a file, a link or an empty folder.
    /// </summary>
    /// <param name="entry">The entry to delete.</param>
    /// <param name="attributes">The attributes of the entry.</param>
    internal static void DeleteSingle(ResolvedPath entry, FileAttributes attributes)
    {
        PathGuard.VerifyParentUnchanged(entry);
        DeleteInVerifiedFolder(entry, attributes, emptied: true);
    }

    /// <summary>
    /// Permanently deletes a file, a link or an empty folder whose containing
    /// folder the caller has just checked.
    /// </summary>
    /// <param name="entry">The entry to delete.</param>
    /// <param name="attributes">The attributes of the entry.</param>
    /// <param name="emptied">Whether the contents of a folder were just deleted, so that it is expected to be empty.</param>
    internal static void DeleteInVerifiedFolder(ResolvedPath entry, FileAttributes attributes, bool emptied)
    {
        // Windows removes links to folders like folders, Unix removes every link like a file.
        if (IsRealDirectory(attributes) || (OperatingSystem.IsWindows() && attributes.HasFlag(FileAttributes.Directory)))
        {
            DeleteFolder(entry.FullPath, emptied ? MaxRemovalRetries : 0);
        }
        else
        {
            File.Delete(entry.FullPath);
        }
    }

    /// <summary>
    /// Lists the names inside a folder, checking that it was not replaced by a link.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The entry names.</returns>
    internal static string[] EnumerateNames(ResolvedPath folder)
    {
        PathGuard.VerifyUnchanged(folder);
        return Directory.EnumerateFileSystemEntries(folder.FullPath, "*", EnumerateEverything)
            .Select(path => Path.GetFileName(path))
            .ToArray();
    }

    /// <summary>
    /// Runs a step whose failure does not matter as much as the contents do. Some
    /// network file systems support neither permissions nor setting times.
    /// </summary>
    /// <param name="action">The step.</param>
    internal static void BestEffort(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileManagerException)
        {
        }
    }

    /// <summary>
    /// Creates the error for a name that is already in use.
    /// </summary>
    /// <returns>The exception.</returns>
    internal static FileManagerException AlreadyExists()
    {
        return new FileManagerException(FileManagerError.AlreadyExists, "An item with this name already exists.");
    }

    // The whole path is checked once per folder, when its entries are listed.
    // Reading the attributes of each entry covers the last component.
    private static void DeleteTree(ResolvedPath entry, int depth)
    {
        if (FindAttributes(entry.FullPath) is not { } attributes)
        {
            return;
        }

        if (IsRealDirectory(attributes))
        {
            RequireDepth(depth);
            foreach (var name in EnumerateNames(entry))
            {
                DeleteTree(entry.Child(name), depth + 1);
            }
        }

        DeleteInVerifiedFolder(entry, attributes, emptied: true);
    }

    // On SMB, a deleted file stays in its folder until nobody has it open anymore.
    // That includes programs the server just started, which for a moment share
    // every file it has open.
    private static void DeleteFolder(string path, int retries)
    {
        const int NotEmpty = 39;

        while (true)
        {
            try
            {
                Directory.Delete(path, recursive: false);
                return;
            }
            catch (IOException ex) when (retries-- > 0 && OperatingSystem.IsLinux() && ex.HResult == NotEmpty)
            {
                Thread.Sleep(RemovalRetryDelay);
            }
        }
    }

    private static string NumberedName(string name, bool isDirectory, int number)
    {
        if (number == 0)
        {
            return name;
        }

        // The leading dot of a hidden file does not start an extension.
        var extensionStart = isDirectory ? -1 : name.LastIndexOf('.');
        var split = extensionStart > 0 ? extensionStart : name.Length;
        return string.Create(CultureInfo.InvariantCulture, $"{name[..split]} ({number}){name[split..]}");
    }
}
