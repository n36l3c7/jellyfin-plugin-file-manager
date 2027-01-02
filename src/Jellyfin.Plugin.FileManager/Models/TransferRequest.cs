using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// Describes a file or folder to move or copy, or an archive to extract.
/// </summary>
public sealed class TransferRequest
{
    /// <summary>
    /// Gets or sets the identifier of the root containing the item.
    /// </summary>
    [Required]
    public string RootId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the item path relative to its root.
    /// </summary>
    [Required]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the identifier of the destination root.
    /// </summary>
    [Required]
    public string DestinationRootId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the destination folder path relative to the destination root. Empty for the root itself.
    /// </summary>
    public string? DestinationPath { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to pick a free name when the name is
    /// taken, instead of failing.
    /// </summary>
    public bool KeepBoth { get; set; }
}
