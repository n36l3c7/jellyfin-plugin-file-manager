using System;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// The contents of a text file opened for editing.
/// </summary>
/// <param name="Path">The normalized path relative to the root.</param>
/// <param name="Content">The text, without byte order mark and with its original line endings.</param>
/// <param name="Modified">The last write time in UTC. Sent back unchanged when saving, to detect conflicts.</param>
/// <param name="Size">The file size in bytes.</param>
public sealed record TextFile(string Path, string Content, DateTimeOffset Modified, long Size);
