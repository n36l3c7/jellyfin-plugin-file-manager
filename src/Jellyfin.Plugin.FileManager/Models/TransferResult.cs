namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// The outcome of a move, a copy or an extraction.
/// </summary>
/// <param name="Entry">The entry at its destination. The path is relative to the destination root.</param>
/// <param name="SkippedLinks">The number of symbolic links inside the folder or archive that were not created at the destination. For archives this includes other special files.</param>
public sealed record TransferResult(FileEntry Entry, int SkippedLinks);
