using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// Identifies the file or folder an archive ticket is requested for.
/// </summary>
public sealed class ArchiveRequest
{
    /// <summary>
    /// Gets or sets the identifier of the root containing the item.
    /// </summary>
    [Required]
    public string RootId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the item path relative to the root. Empty for the root itself.
    /// </summary>
    public string? Path { get; set; }
}
