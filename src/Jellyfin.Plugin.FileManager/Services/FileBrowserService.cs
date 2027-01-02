using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Read-only access to the configured roots.
/// </summary>
public sealed class FileBrowserService
{
    private readonly IRootProvider _rootProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileBrowserService"/> class.
    /// </summary>
    /// <param name="rootProvider">The source of configured roots.</param>
    public FileBrowserService(IRootProvider rootProvider)
    {
        _rootProvider = rootProvider;
    }

    /// <summary>
    /// Lists the configured roots.
    /// </summary>
    /// <returns>The roots with their availability.</returns>
    public IReadOnlyList<RootInfo> GetRoots()
    {
        var roots = _rootProvider.GetRoots();
        return roots
            .Where(root => !string.IsNullOrWhiteSpace(root.Id))
            .Select(root => new RootInfo(root.Id, root.Name, root.Path, IsAvailable(root, roots)))
            .ToList();
    }

    /// <summary>
    /// Lists the contents of a folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The folder path relative to the root.</param>
    /// <returns>The folder contents.</returns>
    /// <exception cref="FileManagerException">The folder cannot be listed.</exception>
    public DirectoryListing List(string rootId, string? relativePath)
    {
        return FileSystemErrors.Run(() =>
        {
            var root = _rootProvider.FindRoot(rootId);
            var resolved = PathGuard.Resolve(root, relativePath);
            EntryOperations.RequireDirectory(resolved);

            var entries = new DirectoryInfo(resolved.FullPath)
                .EnumerateFileSystemInfos("*", EntryOperations.EnumerateEverything)
                .Where(info => !PathGuard.IsTrashName(info.Name))
                .Select(info => EntryFactory.Create(root, resolved.RelativePath, info))
                .ToList();
            return new DirectoryListing(resolved.RootId, resolved.RelativePath, entries);
        });
    }

    /// <summary>
    /// Reports the space of the volume that holds a folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The folder path relative to the root.</param>
    /// <returns>The free and total space.</returns>
    /// <exception cref="FileManagerException">The folder or its volume cannot be read.</exception>
    public VolumeSpace GetSpace(string rootId, string? relativePath)
    {
        return FileSystemErrors.Run(() =>
        {
            var resolved = PathGuard.Resolve(_rootProvider.FindRoot(rootId), relativePath);
            EntryOperations.RequireDirectory(resolved);

            try
            {
                // On Unix this queries the file system holding the path itself, so
                // mounts below the root are reported correctly.
                var drive = new DriveInfo(resolved.FullPath);
                return new VolumeSpace(drive.AvailableFreeSpace, drive.TotalSize);
            }
            catch (ArgumentException ex)
            {
                // Windows only knows the volumes of drive letters, not network shares.
                throw new FileManagerException(FileManagerError.IoError, "The space of this volume cannot be read.", ex);
            }
        });
    }

    /// <summary>
    /// Validates that a path points to an existing file.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The file path relative to the root.</param>
    /// <returns>The validated file path.</returns>
    /// <exception cref="FileManagerException">The path is not a readable file inside the root.</exception>
    public ResolvedPath ResolveFile(string rootId, string? relativePath)
    {
        return FileSystemErrors.Run(() =>
        {
            var resolved = PathGuard.Resolve(_rootProvider.FindRoot(rootId), relativePath);
            EntryOperations.RequireFile(resolved);
            return resolved;
        });
    }

    /// <summary>
    /// Opens an existing file for reading.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The file path relative to the root.</param>
    /// <returns>The validated path and the open file. The caller disposes the stream.</returns>
    /// <exception cref="FileManagerException">The path is not a readable file inside the root.</exception>
    public (ResolvedPath Path, FileStream Content) OpenFile(string rootId, string? relativePath)
    {
        var resolved = ResolveFile(rootId, relativePath);
        return (resolved, SafeFile.OpenRead(resolved));
    }

    private static bool IsAvailable(RootFolder root, IReadOnlyList<RootFolder> roots)
    {
        try
        {
            PathGuard.RequireOutsideTrash(root, roots);
            PathGuard.Resolve(root, null);
            return true;
        }
        catch (FileManagerException)
        {
            return false;
        }
    }
}
