using System.IO;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// A client-supplied path that has been validated and confined to a root.
/// </summary>
/// <param name="RootId">The identifier of the root the path belongs to.</param>
/// <param name="RelativePath">The normalized path relative to the root, using forward slashes. Empty for the root itself.</param>
/// <param name="FullPath">The absolute path on the server, with symbolic links resolved.</param>
/// <param name="RealRoot">The absolute path of the root folder, with symbolic links resolved.</param>
public sealed record ResolvedPath(string RootId, string RelativePath, string FullPath, string RealRoot)
{
    /// <summary>
    /// Gets the path of an entry directly inside this folder. The entry itself is not resolved.
    /// </summary>
    /// <param name="name">The entry name.</param>
    /// <returns>The entry path.</returns>
    internal ResolvedPath Child(string name)
    {
        return this with
        {
            RelativePath = RelativePath.Length == 0 ? name : RelativePath + "/" + name,
            FullPath = Path.Combine(FullPath, name),
        };
    }
}
