using System;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// A deleted file or folder that can be restored.
/// </summary>
/// <param name="Id">The identifier of the item inside the trash.</param>
/// <param name="Name">The original name.</param>
/// <param name="OriginalPath">The original path relative to the root, using forward slashes.</param>
/// <param name="IsDirectory">Whether the item is a folder.</param>
/// <param name="Size">The size in bytes, or null for folders and links.</param>
/// <param name="Deleted">The moment the item was deleted, in UTC.</param>
public sealed record TrashItem(string Id, string Name, string OriginalPath, bool IsDirectory, long? Size, DateTimeOffset Deleted);
