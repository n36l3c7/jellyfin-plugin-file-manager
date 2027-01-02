using System;
using System.IO;
using System.Linq;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// The Unix permissions a program that asks for no particular ones would get.
/// </summary>
internal static class DefaultPermissions
{
    /// <summary>
    /// Returns the permissions of a new file.
    /// </summary>
    /// <returns>The permissions.</returns>
    internal static UnixFileMode ForFiles()
    {
        return (UnixFileMode)(0b110_110_110 & ~ReadMask());
    }

    /// <summary>
    /// Returns the permissions of a new folder.
    /// </summary>
    /// <returns>The permissions.</returns>
    internal static UnixFileMode ForFolders()
    {
        return (UnixFileMode)(0b111_111_111 & ~ReadMask());
    }

    // The process-wide mask can only be read without changing it through this file.
    private static int ReadMask()
    {
        const int WriteForGroupAndOthers = 0b000_010_010;
        const string Prefix = "Umask:";

        var line = OperatingSystem.IsLinux()
            ? File.ReadLines("/proc/self/status").FirstOrDefault(line => line.StartsWith(Prefix, StringComparison.Ordinal))
            : null;
        return line is null ? WriteForGroupAndOthers : Convert.ToInt32(line[Prefix.Length..].Trim(), 8);
    }
}
