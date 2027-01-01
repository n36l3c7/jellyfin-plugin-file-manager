namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// A client-supplied path that has been validated and confined to a root.
/// </summary>
/// <param name="RootId">The identifier of the root the path belongs to.</param>
/// <param name="RelativePath">The normalized path relative to the root, using forward slashes. Empty for the root itself.</param>
/// <param name="FullPath">The absolute path on the server, with symbolic links resolved.</param>
public sealed record ResolvedPath(string RootId, string RelativePath, string FullPath);
