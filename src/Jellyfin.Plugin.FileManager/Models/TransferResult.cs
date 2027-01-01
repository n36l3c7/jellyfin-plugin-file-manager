namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// The outcome of a move or a copy.
/// </summary>
/// <param name="Entry">The entry at its destination. The path is relative to the destination root.</param>
/// <param name="SkippedLinks">The number of symbolic links inside the folder that were not copied.</param>
public sealed record TransferResult(FileEntry Entry, int SkippedLinks);
