using System;
using System.IO;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// The facts about an entry collected before an operation changes it.
/// </summary>
/// <param name="IsDirectory">Whether the entry is a real folder.</param>
/// <param name="IsLink">Whether the entry is a link.</param>
/// <param name="Size">The size in bytes, or null for folders and links.</param>
/// <param name="Modified">The last write time in UTC.</param>
internal sealed record KnownEntry(bool IsDirectory, bool IsLink, long? Size, DateTime Modified)
{
    /// <summary>
    /// Collects the facts about an existing entry.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The facts.</returns>
    /// <exception cref="FileManagerException">Nothing exists at the path.</exception>
    internal static KnownEntry Of(ResolvedPath entry)
    {
        var attributes = EntryOperations.RequireAttributes(entry);
        var isLink = attributes.HasFlag(FileAttributes.ReparsePoint);
        var isDirectory = EntryOperations.IsRealDirectory(attributes);
        var info = new FileInfo(entry.FullPath);
        return new KnownEntry(isDirectory, isLink, isDirectory || isLink ? null : info.Length, FileTimes.ModifiedOf(info));
    }
}
