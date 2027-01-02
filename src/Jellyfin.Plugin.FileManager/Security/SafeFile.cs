using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Opens files and verifies where the opened handle really is. A folder replaced
/// by a symbolic link after its path was validated is therefore detected before
/// any content is read or written.
/// </summary>
public static class SafeFile
{
    private const int BufferSize = 81920;

    private const UnixFileMode PermissionBits =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>
    /// Opens an existing file for reading.
    /// </summary>
    /// <param name="path">The validated file path.</param>
    /// <returns>The open file.</returns>
    /// <exception cref="FileManagerException">The file cannot be opened or is outside the root.</exception>
    public static FileStream OpenRead(ResolvedPath path)
    {
        // Sharing is unrestricted so that files in use by other programs stay readable.
        return Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    /// <summary>
    /// Creates a new file for writing. An existing file is never opened. On Unix
    /// only the server user can access it until other permissions are set.
    /// </summary>
    /// <param name="path">The validated file path.</param>
    /// <returns>The open file.</returns>
    /// <exception cref="FileManagerException">The file exists, cannot be created or is outside the root.</exception>
    public static FileStream CreateNew(ResolvedPath path)
    {
        return Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    /// <summary>
    /// Sets the Unix permissions of a folder, unless it was replaced since its path
    /// was validated. Special bits, such as an inherited group, are kept. Does nothing on Windows.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="permissions">The permissions to apply.</param>
    internal static void SetFolderPermissions(ResolvedPath folder, UnixFileMode permissions)
    {
        if (OperatingSystem.IsLinux())
        {
            using var handle = OpenWithoutBlocking(folder.FullPath);
            if (string.Equals(new FileInfo(HandlePath.DescriptorPath(handle)).LinkTarget, folder.FullPath, StringComparison.Ordinal))
            {
                SetPermissions(handle, permissions);
            }
        }
        else if (!OperatingSystem.IsWindows())
        {
            PathGuard.VerifyUnchanged(folder);
            File.SetUnixFileMode(folder.FullPath, permissions & PermissionBits);
        }
    }

    /// <summary>
    /// Sets the Unix permissions of an open file, keeping its special bits. Does nothing on Windows.
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <param name="readPermissions">Returns the permissions to apply.</param>
    internal static void SetPermissions(SafeFileHandle file, Func<UnixFileMode> readPermissions)
    {
        if (!OperatingSystem.IsWindows())
        {
            SetPermissions(file, readPermissions());
        }
    }

    /// <summary>
    /// Gives an open file the Unix permissions of another one. Does nothing on Windows.
    /// </summary>
    /// <param name="source">The open file to read the permissions from.</param>
    /// <param name="target">The open file to change.</param>
    internal static void CopyPermissions(SafeFileHandle source, SafeFileHandle target)
    {
        if (!OperatingSystem.IsWindows())
        {
            SetPermissions(target, File.GetUnixFileMode(source));
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void SetPermissions(SafeFileHandle file, UnixFileMode permissions)
    {
        var specialBits = File.GetUnixFileMode(file) & ~PermissionBits;
        File.SetUnixFileMode(file, (permissions & PermissionBits) | specialBits);
    }

    private static FileStream Open(ResolvedPath path, FileMode mode, FileAccess access, FileShare share)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (OperatingSystem.IsLinux() && mode == FileMode.Open)
        {
            return OpenReadOnLinux(path);
        }

        var options = new FileStreamOptions
        {
            Mode = mode,
            Access = access,
            Share = share,
            BufferSize = BufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };
        if (!OperatingSystem.IsWindows() && mode == FileMode.CreateNew)
        {
            // Nobody else reads the file until its final permissions are known.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        FileStream stream;
        try
        {
            stream = new FileStream(path.FullPath, options);
        }
        catch (Exception ex) when (mode == FileMode.CreateNew && ex is (IOException or UnauthorizedAccessException) && EntryExists(path.FullPath))
        {
            // Windows denies access if the name belongs to a folder.
            throw new FileManagerException(FileManagerError.AlreadyExists, "An item with this name already exists.", ex);
        }
        catch (Exception ex) when (FileSystemErrors.Translate(ex) is { } translated)
        {
            throw translated;
        }

        try
        {
            Verify(stream.SafeFileHandle, path);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // The runtime library would wait forever for a writer when the path is a named pipe,
    // and treats devices like regular files.
    [SupportedOSPlatform("linux")]
    private static FileStream OpenReadOnLinux(ResolvedPath path)
    {
        SafeFileHandle handle;
        try
        {
            handle = OpenWithoutBlocking(path.FullPath);
        }
        catch (Exception ex) when (FileSystemErrors.Translate(ex) is { } translated)
        {
            throw translated;
        }

        try
        {
            Verify(handle, path);

            // Old sandboxes forbid asking for the type. Folders and pipes can be told apart without it.
            if (!(FileStatus.IsRegular(handle) ?? !Directory.Exists(HandlePath.DescriptorPath(handle))))
            {
                throw NotRegular();
            }

            var stream = new FileStream(handle, FileAccess.Read, BufferSize, handle.IsAsync);
            return stream.CanSeek ? stream : throw NotRegular();
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenWithoutBlocking(string path)
    {
        const int NonBlocking = 0x800;
        const int CloseOnExec = 0x80000;
        const int Interrupted = 4;
        const int NoSuchDevice = 6;

        while (true)
        {
            var handle = NativeMethods.Open(path, NonBlocking | CloseOnExec);
            if (!handle.IsInvalid)
            {
                return handle;
            }

            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error != Interrupted)
            {
                // Sockets cannot be opened at all.
                throw error == NoSuchDevice ? NotRegular() : FileSystemErrors.FromUnixError(error);
            }
        }
    }

    private static void Verify(SafeFileHandle handle, ResolvedPath path)
    {
        try
        {
            HandlePath.Verify(handle, path.RealRoot);
        }
        catch (Exception ex) when (ex is not FileManagerException)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "The location of the file cannot be verified.", ex);
        }
    }

    private static FileManagerException NotRegular()
    {
        return new FileManagerException(FileManagerError.NotAFile, "Only regular files can be read.");
    }

    // Unlike File.Exists, this also sees links without a target.
    private static bool EntryExists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
