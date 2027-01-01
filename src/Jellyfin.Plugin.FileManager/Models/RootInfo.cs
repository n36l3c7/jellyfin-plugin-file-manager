namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// A configured root as shown to clients.
/// </summary>
/// <param name="Id">The identifier used to address the root.</param>
/// <param name="Name">The display name.</param>
/// <param name="Path">The absolute folder path on the server.</param>
/// <param name="Available">Whether the folder currently exists and can be browsed.</param>
public sealed record RootInfo(string Id, string Name, string Path, bool Available);
