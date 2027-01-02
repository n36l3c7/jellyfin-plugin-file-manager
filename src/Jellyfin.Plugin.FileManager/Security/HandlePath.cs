using System;
using System.Globalization;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Asks the operating system where an open file really is.
/// </summary>
internal static class HandlePath
{
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;

    // FILE_FLAG_BACKUP_SEMANTICS, needed to open folders, and FILE_FLAG_OPEN_REPARSE_POINT.
    private const uint OpenEntryItself = 0x02000000 | 0x00200000;

    private const string ExtendedPrefix = @"\\?\";
    private const string ExtendedUncPrefix = @"\\?\UNC\";

    /// <summary>
    /// Checks that an open file is located inside a root.
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <param name="realRoot">The root path with symbolic links resolved.</param>
    /// <exception cref="FileManagerException">The file is elsewhere or its location is unknown.</exception>
    internal static void Verify(SafeFileHandle file, string realRoot)
    {
        string? path;
        if (OperatingSystem.IsWindows())
        {
            path = OfWindowsHandle(file);

            // The configured root may use a short name or a mapped drive, which
            // the handle path never does, so both sides are normalized the same way.
            realRoot = OfEntry(realRoot);
        }
        else if (OperatingSystem.IsLinux())
        {
            // A file unlinked in the meantime gets a " (deleted)" suffix, which
            // does not affect whether the path is below the root.
            path = new FileInfo(DescriptorPath(file)).LinkTarget;
        }
        else
        {
            // Best effort: other platforms have no equivalent, and only the
            // checks made before opening apply there.
            return;
        }

        if (string.IsNullOrEmpty(path))
        {
            throw Unknown();
        }

        if (!PathGuard.IsWithin(realRoot, path))
        {
            throw new FileManagerException(FileManagerError.OutsideRoot, "The path leaves its root folder.");
        }
    }

    /// <summary>
    /// Gets the Linux pseudo path that stands for an open file.
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <returns>The path of the descriptor.</returns>
    internal static string DescriptorPath(SafeFileHandle file)
    {
        return "/proc/self/fd/" + file.DangerousGetHandle().ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Gets the normalized path of an entry without following it if it is a link.
    /// Only Windows has alternative spellings to normalize. Elsewhere, and for
    /// entries that cannot be opened, the path is returned unchanged.
    /// </summary>
    /// <param name="path">The absolute path of the entry.</param>
    /// <returns>The normalized path.</returns>
    internal static string OfEntry(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        using var handle = NativeMethods.CreateFile(ToExtended(path), 0, ShareAll, 0, OpenExisting, OpenEntryItself, 0);
        return handle.IsInvalid ? path : OfWindowsHandle(handle) ?? path;
    }

    /// <summary>
    /// Adds the prefix that lifts the Windows path length limit.
    /// </summary>
    /// <param name="path">The absolute path.</param>
    /// <returns>The prefixed path.</returns>
    internal static string ToExtended(string path)
    {
        if (path.StartsWith(ExtendedPrefix, StringComparison.Ordinal))
        {
            return path;
        }

        return path.StartsWith(@"\\", StringComparison.Ordinal)
            ? ExtendedUncPrefix + path[2..]
            : ExtendedPrefix + path;
    }

    private static string? OfWindowsHandle(SafeFileHandle handle)
    {
        var buffer = new char[512];
        var length = NativeMethods.GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length >= buffer.Length)
        {
            buffer = new char[length];
            length = NativeMethods.GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        }

        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }

        var path = new string(buffer, 0, (int)length);
        if (path.StartsWith(ExtendedUncPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[ExtendedUncPrefix.Length..];
        }

        return path.StartsWith(ExtendedPrefix, StringComparison.Ordinal) ? path[ExtendedPrefix.Length..] : path;
    }

    private static FileManagerException Unknown()
    {
        return new FileManagerException(FileManagerError.InvalidPath, "The location of the file cannot be verified.");
    }
}
