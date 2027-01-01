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
    private static readonly EnumerationOptions ListingOptions = new()
    {
        AttributesToSkip = FileAttributes.None,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
    };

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
        return _rootProvider.GetRoots()
            .Where(root => !string.IsNullOrWhiteSpace(root.Id))
            .Select(root => new RootInfo(root.Id, root.Name, root.Path, IsAvailable(root)))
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
        var resolved = Resolve(rootId, relativePath);
        if (!Directory.Exists(resolved.FullPath))
        {
            throw File.Exists(resolved.FullPath)
                ? new FileManagerException(FileManagerError.NotADirectory, "The path is not a folder.")
                : new FileManagerException(FileManagerError.NotFound, "The folder does not exist.");
        }

        try
        {
            var entries = new DirectoryInfo(resolved.FullPath)
                .EnumerateFileSystemInfos("*", ListingOptions)
                .Select(info => ToEntry(resolved.RelativePath, info))
                .ToList();
            return new DirectoryListing(resolved.RootId, resolved.RelativePath, entries);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new FileManagerException(FileManagerError.AccessDenied, "Access to the folder is denied.", ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            // The folder was removed while it was being listed.
            throw new FileManagerException(FileManagerError.NotFound, "The folder does not exist.", ex);
        }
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
        var resolved = Resolve(rootId, relativePath);
        if (File.Exists(resolved.FullPath))
        {
            return resolved;
        }

        throw Directory.Exists(resolved.FullPath)
            ? new FileManagerException(FileManagerError.NotAFile, "The path is not a file.")
            : new FileManagerException(FileManagerError.NotFound, "The file does not exist.");
    }

    private ResolvedPath Resolve(string rootId, string? relativePath)
    {
        var root = _rootProvider.GetRoots()
            .FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.Id)
                && string.Equals(candidate.Id, rootId, StringComparison.Ordinal));
        if (root is null)
        {
            throw new FileManagerException(FileManagerError.RootNotFound, "The root is not configured.");
        }

        return PathGuard.Resolve(root, relativePath);
    }

    private static bool IsAvailable(RootFolder root)
    {
        try
        {
            PathGuard.Resolve(root, null);
            return true;
        }
        catch (FileManagerException)
        {
            return false;
        }
    }

    private static FileEntry ToEntry(string parentPath, FileSystemInfo info)
    {
        var path = parentPath.Length == 0 ? info.Name : parentPath + "/" + info.Name;
        var isDirectory = info is DirectoryInfo;
        return new FileEntry(
            info.Name,
            path,
            isDirectory,
            info.LinkTarget is not null,
            isDirectory ? null : ReadSize(info),
            info.LastWriteTimeUtc);
    }

    private static long? ReadSize(FileSystemInfo info)
    {
        try
        {
            return ((FileInfo)info).Length;
        }
        catch (IOException)
        {
            // Dangling links and files removed mid-listing have no readable size.
            return null;
        }
    }
}
