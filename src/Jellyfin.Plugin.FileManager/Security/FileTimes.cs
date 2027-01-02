using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Reads modification times. File systems can store times the runtime library
/// cannot express, for which it throws. One such file must not make a whole
/// folder unusable, so these times read as the Unix epoch.
/// </summary>
internal static class FileTimes
{
    /// <summary>
    /// Reads the modification time of an entry without following it.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The time in UTC.</returns>
    internal static DateTime ModifiedOf(FileSystemInfo entry)
    {
        return Read(() => entry.LastWriteTimeUtc);
    }

    /// <summary>
    /// Reads the modification time of an open file.
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <returns>The time in UTC.</returns>
    internal static DateTime ModifiedOf(SafeFileHandle file)
    {
        return Read(() => File.GetLastWriteTimeUtc(file));
    }

    /// <summary>
    /// Sets the modification time of an open file, whatever it was opened for.
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <param name="path">The path of the file.</param>
    /// <param name="modified">The time in UTC.</param>
    internal static void SetModified(FileStream file, ResolvedPath path, DateTime modified)
    {
        if (OperatingSystem.IsWindows())
        {
            // A file opened for reading does not allow this.
            File.SetLastWriteTimeUtc(path.FullPath, modified);
        }
        else
        {
            File.SetLastWriteTimeUtc(file.SafeFileHandle, modified);
        }
    }

    private static DateTime Read(Func<DateTime> read)
    {
        try
        {
            return read();
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.UnixEpoch;
        }
    }
}
