using System.Collections.Generic;
using Jellyfin.Plugin.FileManager.Configuration;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Supplies the currently configured roots.
/// </summary>
public interface IRootProvider
{
    /// <summary>
    /// Gets the configured roots.
    /// </summary>
    /// <returns>The roots, in configuration order.</returns>
    IReadOnlyList<RootFolder> GetRoots();
}
