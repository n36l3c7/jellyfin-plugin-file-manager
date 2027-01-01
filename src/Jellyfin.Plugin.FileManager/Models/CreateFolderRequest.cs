using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// Describes a folder to create.
/// </summary>
public sealed class CreateFolderRequest
{
    /// <summary>
    /// Gets or sets the identifier of the root to create the folder in.
    /// </summary>
    [Required]
    public string RootId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the parent folder path relative to the root. Empty for the root itself.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>
    /// Gets or sets the name of the new folder.
    /// </summary>
    [Required]
    public string Name { get; set; } = string.Empty;
}
