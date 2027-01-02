namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Starts scans of the media library.
/// </summary>
public interface ILibraryScanScheduler
{
    /// <summary>
    /// Reports that files were changed. If enabled in the settings, one scan is
    /// queued after a period without further changes, or after a maximum delay. Never fails.
    /// </summary>
    void NotifyChanged();

    /// <summary>
    /// Queues a scan right away, whatever the settings say.
    /// </summary>
    void ScanNow();
}
