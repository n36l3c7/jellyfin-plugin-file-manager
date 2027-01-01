using System;
using System.Diagnostics.CodeAnalysis;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.FileManager.Configuration;

/// <summary>
/// Persisted plugin settings.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the folders the file manager is allowed to work in.
    /// Nothing outside these folders is reachable.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Required by the XML configuration serializer.")]
    public RootFolder[] Roots { get; set; } = Array.Empty<RootFolder>();
}
