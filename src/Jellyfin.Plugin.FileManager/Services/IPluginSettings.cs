namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Supplies the current values of the plugin settings.
/// </summary>
public interface IPluginSettings
{
    /// <summary>
    /// Gets how many days deleted items stay in the trash. Zero keeps them forever.
    /// </summary>
    int TrashRetentionDays { get; }

    /// <summary>
    /// Gets the largest accepted upload in bytes. Zero means no limit.
    /// </summary>
    long MaxUploadSizeBytes { get; }

    /// <summary>
    /// Gets the largest total size of the files extracted from one archive in bytes. Zero means no limit.
    /// </summary>
    long MaxExtractSizeBytes { get; }

    /// <summary>
    /// Gets a value indicating whether changes made through the plugin lead to a library scan.
    /// </summary>
    bool ScanLibraryAfterChanges { get; }
}
