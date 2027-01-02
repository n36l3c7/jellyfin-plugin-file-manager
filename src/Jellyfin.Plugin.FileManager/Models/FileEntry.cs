using System;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// A file or folder inside a root.
/// </summary>
/// <param name="Name">The entry name.</param>
/// <param name="Path">The path relative to the root, using forward slashes.</param>
/// <param name="IsDirectory">Whether the entry is a folder.</param>
/// <param name="IsLink">Whether the entry is a symbolic link.</param>
/// <param name="Size">The size in bytes, or null for folders and unreadable entries.</param>
/// <param name="Modified">The last write time in UTC.</param>
/// <param name="Mode">The Unix permission bits, such as <c>rw-r--r--</c>. Null on Windows, for symbolic links and where not read.</param>
public sealed record FileEntry(string Name, string Path, bool IsDirectory, bool IsLink, long? Size, DateTime Modified, string? Mode = null);
