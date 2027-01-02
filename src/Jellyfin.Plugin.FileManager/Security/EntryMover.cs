using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// The result of renaming an entry.
/// </summary>
internal enum MoveOutcome
{
    /// <summary>The entry was renamed.</summary>
    Moved,

    /// <summary>Something already exists at the target. Nothing changed.</summary>
    TargetExists,

    /// <summary>Source and target are on different file systems. Nothing changed.</summary>
    DifferentFileSystem,
}

/// <summary>
/// Renames files, folders and links. The runtime library is not used because on
/// Unix it silently copies files, following links, when the target is on another
/// file system, and because it checks for an existing target separately.
/// </summary>
internal static class EntryMover
{
    private const int CurrentDirectory = -100;
    private const uint NoReplace = 1;
    private const uint ReplaceExisting = 1;

    /// <summary>
    /// Renames an entry without following it and without replacing the target.
    /// </summary>
    /// <param name="source">The absolute path of the entry.</param>
    /// <param name="target">The absolute new path.</param>
    /// <returns>The outcome.</returns>
    internal static MoveOutcome Move(string source, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            return MoveOnWindows(source, target, 0);
        }

        if (OperatingSystem.IsLinux() && TryMoveExclusively(source, target) is { } outcome)
        {
            return outcome;
        }

        // Without support for an exclusive rename, the target is checked right before.
        return EntryExists(target) ? MoveOutcome.TargetExists : Rename(source, target);
    }

    /// <summary>
    /// Changes the case of an entry name on a case-insensitive file system, where
    /// the target already exists because it is the source.
    /// </summary>
    /// <param name="source">The absolute path of the entry.</param>
    /// <param name="target">The absolute new path, differing only by case.</param>
    /// <returns>The outcome.</returns>
    internal static MoveOutcome ChangeCase(string source, string target)
    {
        return OperatingSystem.IsWindows() ? MoveOnWindows(source, target, 0) : Rename(source, target);
    }

    /// <summary>
    /// Atomically replaces a file. A reader sees either the old or the new one.
    /// If the target is a link, the link itself is replaced.
    /// </summary>
    /// <param name="source">The absolute path of the new file.</param>
    /// <param name="target">The absolute path of the file to replace.</param>
    /// <returns>The outcome.</returns>
    internal static MoveOutcome Replace(string source, string target)
    {
        return OperatingSystem.IsWindows() ? MoveOnWindows(source, target, ReplaceExisting) : Rename(source, target);
    }

    private static MoveOutcome MoveOnWindows(string source, string target, uint flags)
    {
        if (NativeMethods.MoveFileEx(HandlePath.ToExtended(source), HandlePath.ToExtended(target), flags))
        {
            return MoveOutcome.Moved;
        }

        var error = Marshal.GetLastPInvokeError();
        return error switch
        {
            17 => MoveOutcome.DifferentFileSystem,
            80 or 183 => MoveOutcome.TargetExists,
            2 or 3 => throw new FileNotFoundException(Marshal.GetPInvokeErrorMessage(error)),
            5 => throw new UnauthorizedAccessException(Marshal.GetPInvokeErrorMessage(error)),
            _ => throw new IOException(Marshal.GetPInvokeErrorMessage(error)),
        };
    }

    // Returns null when the C library, the kernel or the file system has no exclusive rename.
    private static MoveOutcome? TryMoveExclusively(string source, string target)
    {
        const int InvalidArgument = 22;
        const int NotImplemented = 38;
        const int NotSupported = 95;

        try
        {
            if (NativeMethods.RenameAt2(CurrentDirectory, source, CurrentDirectory, target, NoReplace) == 0)
            {
                return MoveOutcome.Moved;
            }
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }

        var error = Marshal.GetLastPInvokeError();
        return error is InvalidArgument or NotImplemented or NotSupported ? null : FromUnixError(error);
    }

    private static MoveOutcome Rename(string source, string target)
    {
        return NativeMethods.Rename(source, target) == 0
            ? MoveOutcome.Moved
            : FromUnixError(Marshal.GetLastPInvokeError());
    }

    private static MoveOutcome FromUnixError(int error) => error switch
    {
        18 => MoveOutcome.DifferentFileSystem,
        17 => MoveOutcome.TargetExists,
        _ => throw FileSystemErrors.FromUnixError(error),
    };

    private static bool EntryExists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
