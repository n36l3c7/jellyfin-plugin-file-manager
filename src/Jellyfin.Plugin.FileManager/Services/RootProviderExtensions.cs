using System;
using System.Linq;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Lookups over the configured roots.
/// </summary>
internal static class RootProviderExtensions
{
    /// <summary>
    /// Finds a configured root.
    /// </summary>
    /// <param name="provider">The source of configured roots.</param>
    /// <param name="rootId">The root identifier.</param>
    /// <returns>The root.</returns>
    /// <exception cref="FileManagerException">No root has the identifier.</exception>
    internal static RootFolder FindRoot(this IRootProvider provider, string rootId)
    {
        return provider.GetRoots()
            .FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.Id)
                && string.Equals(candidate.Id, rootId, StringComparison.Ordinal))
            ?? throw new FileManagerException(FileManagerError.RootNotFound, "The root is not configured.");
    }
}
