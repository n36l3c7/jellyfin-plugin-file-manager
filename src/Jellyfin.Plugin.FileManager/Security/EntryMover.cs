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
    private const int NotPermitted = 1;
    private const int Exists = 17;
    private const int CrossDevice = 18;
    private const int InvalidArgument = 22;
    private const int TooManyLinks = 31;
    private const int NotImplemented = 38;
    private const int NotEmpty = 39;
    private const int NotSupported = 95;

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

        return Move(source, target, UnixCalls.System);
    }

    /// <summary>
    /// Renames an entry on Unix without following it and without replacing the
    /// target. What a file system does not support only shows when it is tried,
    /// so each call is replaced by the next best one when it fails that way.
    /// </summary>
    /// <param name="source">The absolute path of the entry.</param>
    /// <param name="target">The absolute new path.</param>
    /// <param name="calls">The system calls. Tests replace them to simulate other file systems.</param>
    /// <returns>The outcome.</returns>
    internal static MoveOutcome Move(string source, string target, UnixCalls calls)
    {
        if (OperatingSystem.IsLinux())
        {
            // NFS, among others, has no exclusive rename.
            var error = calls.RenameExclusively(source, target);
            if (error is not (InvalidArgument or NotImplemented or NotSupported))
            {
                return ToOutcome(error);
            }

            // A second name for the same file is exclusive as well. The entry is never
            // missing: for a moment it has both names.
            error = calls.Link(source, target);
            if (error == 0)
            {
                return FinishLink(source, target, calls);
            }

            // Folders and file systems without hard links report that it is not permitted.
            // Union file systems cannot link across their branches but may still rename.
            if (error is not (NotPermitted or InvalidArgument or NotImplemented or NotSupported or TooManyLinks or CrossDevice))
            {
                return ToOutcome(error);
            }
        }

        // The target is checked right before. If another program creates it in between,
        // it is replaced if it is a file or an empty folder. The system refuses to
        // replace a folder that is not empty.
        return EntryExists(target) ? MoveOutcome.TargetExists : ToOutcome(calls.Rename(source, target));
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
        return OperatingSystem.IsWindows() ? MoveOnWindows(source, target, 0) : ToOutcome(UnixCalls.System.Rename(source, target));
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
        return OperatingSystem.IsWindows() ? MoveOnWindows(source, target, ReplaceExisting) : ToOutcome(UnixCalls.System.Rename(source, target));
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
            _ => throw FileSystemErrors.FromWindowsError(error),
        };
    }

    private static MoveOutcome FinishLink(string source, string target, UnixCalls calls)
    {
        var error = calls.Unlink(source);
        if (error != 0)
        {
            // The entry cannot leave its folder, so it must not appear in the other one either.
            _ = calls.Unlink(target);
        }

        return ToOutcome(error);
    }

    private static MoveOutcome ToOutcome(int error) => error switch
    {
        0 => MoveOutcome.Moved,
        CrossDevice => MoveOutcome.DifferentFileSystem,
        Exists => MoveOutcome.TargetExists,
        NotEmpty when OperatingSystem.IsLinux() => MoveOutcome.TargetExists,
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

    /// <summary>
    /// The system calls behind a move. Each returns zero or an error number.
    /// </summary>
    internal sealed class UnixCalls
    {
        /// <summary>
        /// Gets the calls of the operating system.
        /// </summary>
        internal static UnixCalls System { get; } = new();

        /// <summary>
        /// Gets the rename that fails if the target exists. Linux only.
        /// </summary>
        internal Func<string, string, int> RenameExclusively { get; init; } = CallRenameExclusively;

        /// <summary>
        /// Gets the call that gives a file a second name, failing if the target exists.
        /// </summary>
        internal Func<string, string, int> Link { get; init; } = (source, target) => ErrorOf(NativeMethods.Link(source, target));

        /// <summary>
        /// Gets the call that removes a name of a file.
        /// </summary>
        internal Func<string, int> Unlink { get; init; } = path => ErrorOf(NativeMethods.Unlink(path));

        /// <summary>
        /// Gets the rename that replaces the target.
        /// </summary>
        internal Func<string, string, int> Rename { get; init; } = (source, target) => ErrorOf(NativeMethods.Rename(source, target));

        private static int CallRenameExclusively(string source, string target)
        {
            try
            {
                return ErrorOf(NativeMethods.RenameAt2(CurrentDirectory, source, CurrentDirectory, target, NoReplace));
            }
            catch (EntryPointNotFoundException)
            {
                // Missing in older C libraries.
                return NotImplemented;
            }
        }

        private static int ErrorOf(int result)
        {
            return result == 0 ? 0 : Marshal.GetLastPInvokeError();
        }
    }
}
