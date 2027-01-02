using System;
using Jellyfin.Plugin.FileManager.Configuration;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Reads the settings from the live plugin configuration. Negative values count as zero.
/// </summary>
public sealed class PluginSettings : IPluginSettings
{
    private const long BytesPerMiB = 1024 * 1024;

    private readonly Func<PluginConfiguration?> _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginSettings"/> class.
    /// </summary>
    public PluginSettings()
        : this(() => Plugin.Instance?.Configuration)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginSettings"/> class.
    /// </summary>
    /// <param name="configuration">Returns the current configuration.</param>
    internal PluginSettings(Func<PluginConfiguration?> configuration)
    {
        _configuration = configuration;
    }

    /// <inheritdoc />
    public int TrashRetentionDays => Math.Max(0, _configuration()?.TrashRetentionDays ?? 0);

    /// <inheritdoc />
    public long MaxUploadSizeBytes => Math.Max(0, _configuration()?.MaxUploadSizeMiB ?? 0) * BytesPerMiB;

    /// <inheritdoc />
    public long MaxExtractSizeBytes => Math.Max(0, _configuration()?.MaxExtractSizeMiB ?? 0) * BytesPerMiB;

    /// <inheritdoc />
    public bool ScanLibraryAfterChanges => _configuration()?.ScanLibraryAfterChanges ?? false;
}
