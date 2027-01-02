using System;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Reads facts about an open file that the runtime library does not offer.
/// </summary>
[SupportedOSPlatform("linux")]
internal static class FileStatus
{
    private const uint TypeMask = 0x1;
    private const uint OwnerMask = 0x8 | 0x10;

    /// <summary>
    /// Reads the owner and the group of a file.
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <returns>The identifiers, or null if they are not known.</returns>
    internal static (uint User, uint Group)? ReadOwner(SafeFileHandle file)
    {
        const int UserOffset = 20;
        const int GroupOffset = 24;

        return Read(file, OwnerMask) is { } status
            ? (BitConverter.ToUInt32(status, UserOffset), BitConverter.ToUInt32(status, GroupOffset))
            : null;
    }

    /// <summary>
    /// Checks whether a file is a regular one rather than a folder, a device, a pipe or a socket.
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <returns>Whether the file is regular, or null if that is not known.</returns>
    internal static bool? IsRegular(SafeFileHandle file)
    {
        const int ModeOffset = 28;
        const int TypeBits = 0xF000;
        const int Regular = 0x8000;

        return Read(file, TypeMask) is { } status
            ? (BitConverter.ToUInt16(status, ModeOffset) & TypeBits) == Regular
            : null;
    }

    // The layout of this structure is part of the kernel interface and the same
    // on every architecture, unlike the one of the older stat calls.
    private static byte[]? Read(SafeFileHandle file, uint mask)
    {
        const int EmptyPath = 0x1000;
        const int StructureSize = 256;

        var result = new byte[StructureSize];
        try
        {
            return NativeMethods.StatX(file, string.Empty, EmptyPath, mask, result) == 0
                && (BitConverter.ToUInt32(result, 0) & mask) == mask
                    ? result
                    : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }
}
