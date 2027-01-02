using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// Describes a file or folder to rename.
/// </summary>
public sealed class RenameRequest
{
    /// <summary>
    /// Gets or sets the identifier of the root containing the item.
    /// </summary>
    [Required]
    public string RootId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the item path relative to the root.
    /// </summary>
    [Required]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the new name.
    /// </summary>
    [Required]
    public string NewName { get; set; } = string.Empty;
}
