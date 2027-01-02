using System;
using System.IO;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Describes file system entries to clients.
/// </summary>
internal static class EntryFactory
{
    /// <summary>
    /// Describes an entry.
    /// </summary>
    /// <param name="root">The root containing the entry.</param>
    /// <param name="parentPath">The path of the containing folder relative to the root.</param>
    /// <param name="info">The entry.</param>
    /// <returns>The description.</returns>
    internal static FileEntry Create(RootFolder root, string parentPath, FileSystemInfo info)
    {
        var path = parentPath.Length == 0 ? info.Name : parentPath + "/" + info.Name;
        var isLink = info.LinkTarget is not null;
        var (isDirectory, size) = isLink
            ? DescribeLinkTarget(root, path)
            : (info is DirectoryInfo, ReadSize(info));
        var mode = isLink ? null : ReadMode(info);
        return new FileEntry(info.Name, path, isDirectory, isLink, size, FileTimes.ModifiedOf(info), mode);
    }

    /// <summary>
    /// Describes an entry that was just created or moved. The operation succeeded,
    /// so if another process already took the entry away the description falls
    /// back to what was known before.
    /// </summary>
    /// <param name="root">The root containing the entry.</param>
    /// <param name="folder">The containing folder.</param>
    /// <param name="name">The entry name.</param>
    /// <param name="known">What is known about the entry.</param>
    /// <returns>The description.</returns>
    internal static FileEntry CreateResult(RootFolder root, ResolvedPath folder, string name, KnownEntry known)
    {
        var fullPath = Path.Combine(folder.FullPath, name);
        try
        {
            FileSystemInfo info = File.GetAttributes(fullPath).HasFlag(FileAttributes.Directory)
                ? new DirectoryInfo(fullPath)
                : new FileInfo(fullPath);
            return Create(root, folder.RelativePath, info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var path = folder.Child(name).RelativePath;
            return new FileEntry(name, path, known.IsDirectory, known.IsLink, known.Size, known.Modified);
        }
    }

    // Nothing is revealed about a target the client could not open.
    private static (bool IsDirectory, long? Size) DescribeLinkTarget(RootFolder root, string path)
    {
        try
        {
            var target = PathGuard.Resolve(root, path).FullPath;
            return Directory.Exists(target) ? (true, null) : (false, ReadSize(new FileInfo(target)));
        }
        catch (FileManagerException)
        {
            return (false, null);
        }
    }

    // Only for entries that are not links: the bits come from the metadata of the entry itself.
    private static string? ReadMode(FileSystemInfo info)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var mode = info.UnixFileMode;

            // All bits set is how a file that no longer exists is reported.
            if ((int)mode == -1)
            {
                return null;
            }

            return string.Create(9, mode, static (text, bits) =>
            {
                // From UserRead (bit 8) down to OtherExecute (bit 0).
                for (var i = 0; i < text.Length; i++)
                {
                    text[i] = ((int)bits & (1 << (8 - i))) != 0 ? "rwx"[i % 3] : '-';
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long? ReadSize(FileSystemInfo info)
    {
        try
        {
            return (info as FileInfo)?.Length;
        }
        catch (IOException)
        {
            // Dangling links and files removed mid-listing have no readable size.
            return null;
        }
    }
}
