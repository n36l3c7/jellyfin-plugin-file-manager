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

    /// <summary>
    /// Gets or sets how many days deleted items stay in the trash before they are
    /// purged. Zero keeps them forever.
    /// </summary>
    public int TrashRetentionDays { get; set; } = 30;

    /// <summary>
    /// Gets or sets the largest accepted upload in MiB. Zero means no limit.
    /// </summary>
    public int MaxUploadSizeMiB { get; set; }

    /// <summary>
    /// Gets or sets the largest total size in MiB of the files extracted from one
    /// archive. Zero means no limit.
    /// </summary>
    public int MaxExtractSizeMiB { get; set; } = 51200;

    /// <summary>
    /// Gets or sets a value indicating whether the media library is scanned shortly
    /// after files were changed through the plugin.
    /// </summary>
    public bool ScanLibraryAfterChanges { get; set; } = true;
}
