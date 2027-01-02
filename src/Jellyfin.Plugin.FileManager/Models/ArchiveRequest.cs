using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// Identifies the files and folders an archive ticket is requested for.
/// </summary>
public sealed class ArchiveRequest
{
    /// <summary>
    /// Gets or sets the identifier of the root containing the items.
    /// </summary>
    [Required]
    public string RootId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the item path relative to the root. Empty for the root itself.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>
    /// Gets or sets the paths of several items to put in one archive, relative to the root.
    /// Cannot be combined with <see cref="Path"/>. Entry names are relative to the deepest
    /// folder that contains all the items, and the archive is named after that folder.
    /// </summary>
    public IReadOnlyList<string>? Paths { get; set; }
}
