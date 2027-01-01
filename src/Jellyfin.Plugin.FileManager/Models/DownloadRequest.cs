using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// Identifies the file a download ticket is requested for.
/// </summary>
public sealed class DownloadRequest
{
    /// <summary>
    /// Gets or sets the identifier of the root containing the file.
    /// </summary>
    [Required]
    public string RootId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file path relative to the root.
    /// </summary>
    [Required]
    public string Path { get; set; } = string.Empty;
}
