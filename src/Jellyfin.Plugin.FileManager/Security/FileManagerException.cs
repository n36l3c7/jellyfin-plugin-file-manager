using System;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Thrown when a file manager request cannot be served.
/// </summary>
public class FileManagerException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FileManagerException"/> class.
    /// </summary>
    public FileManagerException()
        : this(FileManagerError.InvalidPath, "The request is invalid.")
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileManagerException"/> class.
    /// </summary>
    /// <param name="message">The error message.</param>
    public FileManagerException(string message)
        : this(FileManagerError.InvalidPath, message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileManagerException"/> class.
    /// </summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The underlying exception.</param>
    public FileManagerException(string message, Exception innerException)
        : this(FileManagerError.InvalidPath, message, innerException)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileManagerException"/> class.
    /// </summary>
    /// <param name="error">The reason for the rejection.</param>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The underlying exception, if any.</param>
    public FileManagerException(FileManagerError error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    /// <summary>
    /// Gets the reason for the rejection.
    /// </summary>
    public FileManagerError Error { get; }
}
