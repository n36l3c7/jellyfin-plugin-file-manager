namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// The space of the volume that holds a folder.
/// </summary>
/// <param name="FreeBytes">The bytes available to the server process.</param>
/// <param name="TotalBytes">The size of the volume in bytes.</param>
public sealed record VolumeSpace(long FreeBytes, long TotalBytes);
