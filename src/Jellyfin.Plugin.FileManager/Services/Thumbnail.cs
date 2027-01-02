namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// A scaled-down image.
/// </summary>
/// <param name="Key">Identifies the source, its version and the size. Changes whenever the image does.</param>
/// <param name="ContentType">The content type.</param>
/// <param name="Content">The encoded image.</param>
public sealed record Thumbnail(string Key, string ContentType, byte[] Content);
