using System.Collections.Generic;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// The contents of a folder.
/// </summary>
/// <param name="RootId">The identifier of the root the folder belongs to.</param>
/// <param name="Path">The normalized folder path relative to the root. Empty for the root itself.</param>
/// <param name="Entries">The files and folders directly inside the folder, in no particular order.</param>
public sealed record DirectoryListing(string RootId, string Path, IReadOnlyList<FileEntry> Entries);
