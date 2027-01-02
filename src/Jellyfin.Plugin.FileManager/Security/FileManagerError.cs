namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// The reason a file manager request was rejected.
/// </summary>
public enum FileManagerError
{
    /// <summary>The requested root is not configured.</summary>
    RootNotFound,

    /// <summary>The root is configured but its folder is missing or not absolute.</summary>
    RootUnavailable,

    /// <summary>The relative path is malformed.</summary>
    InvalidPath,

    /// <summary>The path resolves to a location outside its root.</summary>
    OutsideRoot,

    /// <summary>The file or folder does not exist.</summary>
    NotFound,

    /// <summary>A folder was expected but the path is a file.</summary>
    NotADirectory,

    /// <summary>A file was expected but the path is a folder.</summary>
    NotAFile,

    /// <summary>The server process is not allowed to access the path.</summary>
    AccessDenied,

    /// <summary>The download ticket is unknown or expired.</summary>
    TicketInvalid,

    /// <summary>The name of a new file or folder is not allowed.</summary>
    InvalidName,

    /// <summary>Something already exists at the destination.</summary>
    AlreadyExists,

    /// <summary>The upload exceeds the configured size limit.</summary>
    TooLarge,

    /// <summary>The item cannot be moved to the trash.</summary>
    TrashUnavailable,

    /// <summary>The file system reported an error, such as a full disk.</summary>
    IoError,

    /// <summary>The file type or its contents are not supported by the operation.</summary>
    Unsupported,

    /// <summary>The file was changed by someone else since the client read it.</summary>
    Modified,

    /// <summary>The operation was cancelled by a client.</summary>
    Cancelled,
}
