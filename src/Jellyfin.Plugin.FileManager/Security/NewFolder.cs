using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Creates single folders. The runtime library also creates every missing parent,
/// which would quietly bring back a folder that was just deleted or renamed, and
/// accepts a folder that already exists.
/// </summary>
internal static class NewFolder
{
    private const uint PrivateMode = 0b111_000_000;
    private const uint DefaultMode = 0b111_111_111;

    /// <summary>
    /// Creates a folder whose parent exists.
    /// </summary>
    /// <param name="path">The absolute path.</param>
    /// <param name="isPrivate">Whether, on Unix, only the server user can access the folder.</param>
    /// <exception cref="FileManagerException">Something already exists at the path.</exception>
    /// <exception cref="FileNotFoundException">The parent does not exist.</exception>
    internal static void Create(string path, bool isPrivate)
    {
        if (OperatingSystem.IsWindows())
        {
            CreateOnWindows(path);
            return;
        }

        const int Exists = 17;
        if (NativeMethods.MakeDirectory(path, isPrivate ? PrivateMode : DefaultMode) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw error == Exists ? AlreadyExists() : FileSystemErrors.FromUnixError(error);
        }
    }

    private static void CreateOnWindows(string path)
    {
        if (!NativeMethods.CreateDirectory(HandlePath.ToExtended(path), 0))
        {
            var error = Marshal.GetLastPInvokeError();
            throw error is 80 or 183 ? AlreadyExists() : FileSystemErrors.FromWindowsError(error);
        }
    }

    private static FileManagerException AlreadyExists()
    {
        return new FileManagerException(FileManagerError.AlreadyExists, "An item with this name already exists.");
    }
}
