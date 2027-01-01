using System;
using System.Collections.Generic;
using Jellyfin.Plugin.FileManager.Configuration;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Reads the roots from the live plugin configuration.
/// </summary>
public sealed class PluginRootProvider : IRootProvider
{
    /// <inheritdoc />
    public IReadOnlyList<RootFolder> GetRoots()
    {
        return Plugin.Instance?.Configuration.Roots ?? Array.Empty<RootFolder>();
    }
}
