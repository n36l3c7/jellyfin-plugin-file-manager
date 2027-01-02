using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Gives the replacement of a file the owner, group and Unix permissions of the
/// original. Whatever cannot be carried over only ever removes access.
/// </summary>
internal static class FileAccessRights
{
    private const UnixFileMode UserBits = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode GroupBits = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;
    private const uint Unchanged = uint.MaxValue;

    /// <summary>
    /// Transfers the access rights. Does nothing on Windows, where a new file
    /// inherits the rights of its folder.
    /// </summary>
    /// <param name="original">The open original.</param>
    /// <param name="replacement">The open replacement, which only the server user can access so far.</param>
    internal static void Transfer(SafeFileHandle original, SafeFileHandle replacement)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var mode = File.GetUnixFileMode(original);
        if (!OperatingSystem.IsLinux())
        {
            // Neither ownership nor access control lists are known here.
            SafeFile.SetPermissions(replacement, () => mode & UserBits);
            return;
        }

        // Ownership first, while the permissions are still private.
        mode = Restrict(mode, RestoreOwnership(original, replacement), HasAccessList(original));
        if (HasAccessList(replacement))
        {
            // Inherited from the folder. The group bits limit what its entries grant.
            mode &= ~GroupBits;
        }

        SafeFile.SetPermissions(replacement, () => mode);
    }

    /// <summary>
    /// Removes the permissions that could give someone more access than before.
    /// </summary>
    /// <param name="mode">The permissions of the original.</param>
    /// <param name="groupRestored">Whether the replacement belongs to the same group. Its owner does not matter here.</param>
    /// <param name="hasAccessList">Whether the original has an access control list, which is not carried over.</param>
    /// <returns>The permissions for the replacement.</returns>
    internal static UnixFileMode Restrict(UnixFileMode mode, bool groupRestored, bool hasAccessList)
    {
        if (hasAccessList)
        {
            // The list may deny somebody what it grants to everybody else.
            return mode & UserBits;
        }

        if (groupRestored)
        {
            // Common for media shared through a group by services with different users.
            return mode;
        }

        // Members of the old group are now among the others, so these keep only
        // what the group had too.
        var groupAsOthers = (UnixFileMode)((int)(mode & GroupBits) >> 3);
        return mode & (UserBits | groupAsOthers);
    }

    // Returns whether at least the group was restored.
    [SupportedOSPlatform("linux")]
    private static bool RestoreOwnership(SafeFileHandle original, SafeFileHandle replacement)
    {
        if (ReadOwner(original) is not { } wanted)
        {
            return false;
        }

        if (ReadOwner(replacement) != wanted
            && NativeMethods.ChangeOwner(replacement, wanted.User, wanted.Group) != 0)
        {
            // Only privileged processes give files away, but members of a group may assign it.
            _ = NativeMethods.ChangeOwner(replacement, Unchanged, wanted.Group);
        }

        // Some network file systems accept the change without applying it.
        return ReadOwner(replacement)?.Group == wanted.Group;
    }

    // The layout of this structure is part of the kernel interface and the same
    // on every architecture, unlike the one of the older stat calls.
    [SupportedOSPlatform("linux")]
    private static (uint User, uint Group)? ReadOwner(SafeFileHandle file)
    {
        const int EmptyPath = 0x1000;
        const uint UserAndGroup = 0x8 | 0x10;
        const int StructureSize = 256;
        const int UserOffset = 20;
        const int GroupOffset = 24;

        var result = new byte[StructureSize];
        try
        {
            if (NativeMethods.StatX(file, string.Empty, EmptyPath, UserAndGroup, result) != 0
                || (BitConverter.ToUInt32(result, 0) & UserAndGroup) != UserAndGroup)
            {
                return null;
            }
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }

        return (BitConverter.ToUInt32(result, UserOffset), BitConverter.ToUInt32(result, GroupOffset));
    }

    // Anything but a clear "no" counts as a list.
    [SupportedOSPlatform("linux")]
    private static bool HasAccessList(SafeFileHandle file)
    {
        const int NoData = 61;
        const int NotSupported = 95;

        return NativeMethods.GetExtendedAttribute(file, "system.posix_acl_access", 0, 0) >= 0
            || Marshal.GetLastPInvokeError() is not (NoData or NotSupported);
    }
}
