using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Turns file system exceptions into errors that are safe to show to clients.
/// The original messages contain absolute server paths.
/// </summary>
internal static class FileSystemErrors
{
    /// <summary>
    /// Translates an exception.
    /// </summary>
    /// <param name="exception">The exception to translate.</param>
    /// <returns>The translated exception, or null if it is not a file system error.</returns>
    internal static FileManagerException? Translate(Exception exception) => exception switch
    {
        UnauthorizedAccessException => new FileManagerException(
            FileManagerError.AccessDenied, "Access to the item is denied.", exception),
        FileNotFoundException or DirectoryNotFoundException => new FileManagerException(
            FileManagerError.NotFound, "The item does not exist.", exception),
        PathTooLongException => new FileManagerException(
            FileManagerError.InvalidName, "The name or path is too long.", exception),
        IOException => new FileManagerException(
            FileManagerError.IoError, "The file system reported an error. The disk may be full or the item in use.", exception),

        // Metadata the runtime library cannot express, such as a time in the far future.
        ArgumentOutOfRangeException => new FileManagerException(
            FileManagerError.IoError, "The file system reported a value that is not supported.", exception),
        _ => null,
    };

    /// <summary>
    /// Creates the exception the runtime library would throw for a Unix error number.
    /// </summary>
    /// <param name="error">The error number.</param>
    /// <returns>The exception.</returns>
    internal static Exception FromUnixError(int error)
    {
        var message = Marshal.GetPInvokeErrorMessage(error);
        return error switch
        {
            2 or 20 => new FileNotFoundException(message),
            1 or 13 => new UnauthorizedAccessException(message),
            36 when OperatingSystem.IsLinux() => new PathTooLongException(message),
            _ => new IOException(message),
        };
    }

    /// <summary>
    /// Creates the exception the runtime library would throw for a Windows error number.
    /// </summary>
    /// <param name="error">The error number.</param>
    /// <returns>The exception.</returns>
    internal static Exception FromWindowsError(int error)
    {
        var message = Marshal.GetPInvokeErrorMessage(error);
        return error switch
        {
            2 or 3 => new FileNotFoundException(message),
            5 => new UnauthorizedAccessException(message),
            _ => new IOException(message),
        };
    }

    /// <summary>
    /// Runs an operation and translates the file system exceptions it throws.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="operation">The operation to run.</param>
    /// <returns>The result of the operation.</returns>
    internal static T Run<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (Exception ex) when (Translate(ex) is { } translated)
        {
            throw translated;
        }
    }

    /// <summary>
    /// Runs an operation and translates the file system exceptions it throws.
    /// </summary>
    /// <param name="operation">The operation to run.</param>
    internal static void Run(Action operation)
    {
        Run(() =>
        {
            operation();
            return true;
        });
    }

    /// <summary>
    /// Runs an asynchronous operation and translates the file system exceptions it throws.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="operation">The operation to run.</param>
    /// <returns>The result of the operation.</returns>
    internal static async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (Translate(ex) is { } translated)
        {
            throw translated;
        }
    }
}
