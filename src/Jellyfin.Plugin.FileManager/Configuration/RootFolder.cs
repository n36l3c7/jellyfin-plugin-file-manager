namespace Jellyfin.Plugin.FileManager.Configuration;

/// <summary>
/// A folder exposed by the file manager.
/// </summary>
public class RootFolder
{
    /// <summary>
    /// Gets or sets the stable identifier clients use to address this root.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name shown in the user interface.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the absolute path of the folder on the server.
    /// </summary>
    public string Path { get; set; } = string.Empty;
}
