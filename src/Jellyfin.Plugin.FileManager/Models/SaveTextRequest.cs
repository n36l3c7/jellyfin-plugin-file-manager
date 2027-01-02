using System;
using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// Describes the new contents of an existing text file.
/// </summary>
public sealed class SaveTextRequest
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

    /// <summary>
    /// Gets or sets the new text. May be empty. Line endings are converted to those of the existing file.
    /// </summary>
    [Required(AllowEmptyStrings = true)]
    public string? Content { get; set; }

    /// <summary>
    /// Gets or sets the last write time the client got when it opened the file.
    /// </summary>
    [Required]
    public DateTimeOffset? ExpectedModified { get; set; }
}
