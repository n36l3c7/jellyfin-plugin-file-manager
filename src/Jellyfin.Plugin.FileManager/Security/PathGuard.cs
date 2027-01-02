using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.FileManager.Configuration;

namespace Jellyfin.Plugin.FileManager.Security;

/// <summary>
/// Turns client-supplied relative paths into absolute server paths and guarantees
/// the result stays inside the configured root, including after symbolic links
/// are followed. Every file system access of the plugin goes through this class.
/// </summary>
public static class PathGuard
{
    /// <summary>
    /// The folder directly below each root that holds deleted items. It is managed
    /// by the plugin and cannot be addressed by clients. The name is reserved at every
    /// depth, because a root may contain another one.
    /// </summary>
    public const string TrashFolderName = ".trash";

    /// <summary>
    /// The total number of symbolic links followed while resolving one path before
    /// it is rejected, matching the limit the Linux kernel applies.
    /// </summary>
    private const int MaxLinksFollowed = 40;

    /// <summary>
    /// The longest relative path accepted from a client, in characters.
    /// </summary>
    private const int MaxRelativePathLength = 4096;

    /// <summary>
    /// The longest name accepted for a new file or folder, in characters.
    /// </summary>
    private const int MaxNameLength = 255;

    // A backslash is an ordinary file name character on Unix, so only the
    // separators of the current platform split a path.
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private static readonly char[] InvalidSegmentChars = Path.GetInvalidFileNameChars();

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>
    /// Resolves a path relative to a root.
    /// </summary>
    /// <param name="root">The root the path must stay in.</param>
    /// <param name="relativePath">The path relative to the root. Null or empty means the root itself.</param>
    /// <returns>The validated path. The target itself may not exist.</returns>
    /// <exception cref="FileManagerException">The root is unusable, the path is malformed or it leaves the root.</exception>
    public static ResolvedPath Resolve(RootFolder root, string? relativePath)
    {
        ArgumentNullException.ThrowIfNull(root);

        return ResolveSegments(root, SplitSegments(relativePath), followLast: true);
    }

    /// <summary>
    /// Resolves the path of an entry that is going to be changed itself. Unlike
    /// <see cref="Resolve"/>, a symbolic link in the last segment is not followed,
    /// so the operation applies to the link and never to its target.
    /// </summary>
    /// <param name="root">The root the path must stay in.</param>
    /// <param name="relativePath">The path relative to the root.</param>
    /// <returns>The validated path. The entry itself may not exist.</returns>
    /// <exception cref="FileManagerException">The path is the root itself, is malformed or leaves the root.</exception>
    public static ResolvedPath ResolveEntry(RootFolder root, string? relativePath)
    {
        ArgumentNullException.ThrowIfNull(root);

        var segments = SplitSegments(relativePath);
        if (segments.Length == 0)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "The root folder itself cannot be changed.");
        }

        return ResolveSegments(root, segments, followLast: false);
    }

    /// <summary>
    /// Validates the name of a file or folder about to be created. The rules are
    /// the same on every platform, so names stay usable when a volume is shared.
    /// </summary>
    /// <param name="name">The name to validate.</param>
    /// <exception cref="FileManagerException">The name is not allowed.</exception>
    public static void ValidateName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new FileManagerException(FileManagerError.InvalidName, "The name is empty.");
        }

        if (name.Length > MaxNameLength)
        {
            throw new FileManagerException(FileManagerError.InvalidName, "The name is too long.");
        }

        if (name.AsSpan().ContainsAny('/', '\\') || name.IndexOfAny(InvalidSegmentChars) >= 0 || name.Any(char.IsControl))
        {
            throw new FileManagerException(FileManagerError.InvalidName, "The name contains a character that is not allowed.");
        }

        // Also covers "." and "..".
        if (IsWindowsAlias(name))
        {
            throw new FileManagerException(FileManagerError.InvalidName, "The name is reserved or ends with a dot or a space.");
        }

        if (IsTrashName(name))
        {
            throw new FileManagerException(FileManagerError.InvalidName, "The name is reserved for the trash.");
        }
    }

    /// <summary>
    /// Refuses a root that is the trash of another root or located in it, where
    /// deleted items could be changed like any other file.
    /// </summary>
    /// <param name="root">The root about to be used.</param>
    /// <param name="roots">All configured roots.</param>
    /// <exception cref="FileManagerException">The root is in the trash of another one.</exception>
    internal static void RequireOutsideTrash(RootFolder root, IEnumerable<RootFolder> roots)
    {
        // Almost never the case, so the other roots are usually not even looked at.
        if (FindRealRoot(root) is not { } path || !HasTrashName(path))
        {
            return;
        }

        foreach (var other in roots)
        {
            if (FindRealRoot(other) is { } otherPath
                && IsWithin(otherPath, path)
                && path[otherPath.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries) is [var first, ..]
                && IsTrashName(first))
            {
                throw new FileManagerException(FileManagerError.RootUnavailable, "The root folder is inside the trash of another root.");
            }
        }
    }

    /// <summary>
    /// Checks whether an entry has the name of the trash folder. Ignores case
    /// everywhere: Linux also mounts case-insensitive volumes.
    /// </summary>
    /// <param name="name">The name as listed by the file system.</param>
    /// <returns><c>true</c> if the name is reserved.</returns>
    internal static bool IsTrashName(string name)
    {
        return string.Equals(name, TrashFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds a path inside the trash of a root. No component may be a symbolic link.
    /// </summary>
    /// <param name="root">The root that owns the trash.</param>
    /// <param name="segments">The path components below the trash folder. Trusted.</param>
    /// <returns>The path, which may not exist.</returns>
    internal static ResolvedPath ResolveTrash(RootFolder root, params string[] segments)
    {
        var linksFollowed = 0;
        var realRoot = ResolveRoot(root, ref linksFollowed);
        var result = new ResolvedPath(root.Id, string.Empty, realRoot, realRoot).Child(TrashFolderName);
        foreach (var segment in segments)
        {
            result = result.Child(segment);
        }

        VerifyUnchanged(result);
        return result;
    }

    /// <summary>
    /// Checks again that a resolved path goes through no symbolic link. Called
    /// right before and after operations that take a path rather than a handle,
    /// because another process may have replaced a folder since it was resolved.
    /// </summary>
    /// <param name="path">The path to check, including its last component.</param>
    internal static void VerifyUnchanged(ResolvedPath path)
    {
        VerifyUnchanged(path.RealRoot, path.FullPath);
    }

    /// <summary>
    /// Checks only the last component of a path whose containing folder was just checked.
    /// </summary>
    /// <param name="path">The path to check.</param>
    internal static void VerifyLastComponent(ResolvedPath path)
    {
        VerifyNotLink(path.FullPath);
    }

    /// <summary>
    /// Checks again that the folder containing an entry goes through no symbolic link.
    /// </summary>
    /// <param name="path">The entry, which may itself be a link.</param>
    internal static void VerifyParentUnchanged(ResolvedPath path)
    {
        VerifyUnchanged(path.RealRoot, Path.GetDirectoryName(path.FullPath) ?? path.FullPath);
    }

    /// <summary>
    /// Checks whether a path is a trash folder or located below one, at any depth below its root.
    /// </summary>
    /// <param name="path">The path to test.</param>
    /// <returns><c>true</c> if the path belongs to a trash.</returns>
    internal static bool IsInTrash(ResolvedPath path)
    {
        var current = path.RealRoot;
        foreach (var segment in path.FullPath[path.RealRoot.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);

            // On Windows, the trash may be addressed by its generated short name.
            var name = OperatingSystem.IsWindows() && segment.Contains('~', StringComparison.Ordinal)
                ? Path.GetFileName(HandlePath.OfEntry(current))
                : segment;
            if (IsTrashName(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks whether a path is the root folder itself.
    /// </summary>
    /// <param name="path">The path to test.</param>
    /// <returns><c>true</c> if the path is its root.</returns>
    internal static bool IsRoot(ResolvedPath path)
    {
        return string.Equals(path.FullPath, path.RealRoot, PathComparison);
    }

    /// <summary>
    /// Checks whether a path is a root or located below it.
    /// </summary>
    /// <param name="rootPath">The absolute root path.</param>
    /// <param name="path">The absolute path to test.</param>
    /// <returns><c>true</c> if <paramref name="path"/> is inside <paramref name="rootPath"/>.</returns>
    internal static bool IsWithin(string rootPath, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(rootPath);
        var candidate = Path.TrimEndingDirectorySeparator(path);
        if (string.Equals(root, candidate, PathComparison))
        {
            return true;
        }

        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, PathComparison);
    }

    private static ResolvedPath ResolveSegments(RootFolder root, string[] segments, bool followLast)
    {
        // Rejected by name first, so a trash folder replaced by a link is not followed.
        if (segments.Any(IsTrashName))
        {
            throw TrashReserved();
        }

        var linksFollowed = 0;
        var realRoot = ResolveRoot(root, ref linksFollowed);

        var current = realRoot;
        for (var i = 0; i < segments.Length; i++)
        {
            // Checking after every step keeps the guard from probing the file
            // system outside the root while it follows a chain of links.
            current = followLast || i < segments.Length - 1
                ? Step(current, segments[i], ref linksFollowed)
                : Path.Combine(current, segments[i]);
            if (!IsWithin(realRoot, current))
            {
                throw new FileManagerException(FileManagerError.OutsideRoot, "The path leaves its root folder.");
            }
        }

        // Links inside the root can lead to the trash under another name.
        var resolved = new ResolvedPath(root.Id, string.Join('/', segments), current, realRoot);
        return IsInTrash(resolved) ? throw TrashReserved() : resolved;
    }

    private static bool HasTrashName(string path)
    {
        return path.Split(Separators).Any(IsTrashName);
    }

    // Returns null if the root is not usable, which is reported when it is resolved.
    private static string? FindRealRoot(RootFolder root)
    {
        try
        {
            var linksFollowed = 0;
            return HandlePath.OfEntry(ResolveRoot(root, ref linksFollowed));
        }
        catch (FileManagerException)
        {
            return null;
        }
    }

    private static FileManagerException TrashReserved()
    {
        return new FileManagerException(FileManagerError.InvalidPath, "The trash folder cannot be accessed directly.");
    }

    private static void VerifyUnchanged(string realRoot, string fullPath)
    {
        if (!IsWithin(realRoot, fullPath))
        {
            throw new FileManagerException(FileManagerError.OutsideRoot, "The path leaves its root folder.");
        }

        var current = realRoot;
        foreach (var segment in fullPath[realRoot.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!VerifyNotLink(current))
            {
                return;
            }
        }
    }

    // Returns false if nothing exists at the path. One system call for ordinary
    // entries, because this runs for every component of every folder in a tree.
    private static bool VerifyNotLink(string path)
    {
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }

        // Anything else that redirects the path is refused while reading its target.
        return ReadLinkTarget(path) is null
            ? true
            : throw new FileManagerException(FileManagerError.OutsideRoot, "A folder in the path was replaced by a symbolic link.");
    }

    // Windows strips trailing dots and spaces and maps device names to devices,
    // so such a name refers to something else than what it says.
    private static bool IsWindowsAlias(string name)
    {
        if (name[^1] is '.' or ' ')
        {
            return true;
        }

        var dot = name.IndexOf('.', StringComparison.Ordinal);
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4
                && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && (stem[3] is (>= '1' and <= '9') or '\u00B9' or '\u00B2' or '\u00B3'));
    }

    private static string[] SplitSegments(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return [];
        }

        if (relativePath.Length > MaxRelativePathLength)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "The path is too long.");
        }

        var segments = relativePath.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment is "." or ".."
                || segment.IndexOfAny(InvalidSegmentChars) >= 0
                || (OperatingSystem.IsWindows() && IsWindowsAlias(segment)))
            {
                throw new FileManagerException(FileManagerError.InvalidPath, "The path contains an invalid segment.");
            }
        }

        return segments;
    }

    private static string ResolveRoot(RootFolder root, ref int linksFollowed)
    {
        if (string.IsNullOrWhiteSpace(root.Path) || !Path.IsPathFullyQualified(root.Path))
        {
            throw new FileManagerException(FileManagerError.RootUnavailable, "The root folder path is not absolute.");
        }

        var realRoot = Canonicalize(Path.GetFullPath(root.Path), ref linksFollowed);
        if (!Directory.Exists(realRoot))
        {
            throw new FileManagerException(FileManagerError.RootUnavailable, "The root folder does not exist.");
        }

        return realRoot;
    }

    // Resolves every component of an absolute path, so the result contains no
    // symbolic link and no relative segment. Comparing paths as text is only
    // safe on such paths.
    private static string Canonicalize(string absolutePath, ref int linksFollowed)
    {
        var pathRoot = Path.GetPathRoot(absolutePath);
        if (string.IsNullOrEmpty(pathRoot))
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "A symbolic link in the path has an unsupported target.");
        }

        return Walk(pathRoot, absolutePath[pathRoot.Length..], ref linksFollowed);
    }

    private static string Walk(string canonicalStart, string relativePath, ref int linksFollowed)
    {
        var current = canonicalStart;
        foreach (var segment in relativePath.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Step(current, segment, ref linksFollowed);
        }

        return current;
    }

    // Appends one segment to a canonical folder path and returns the canonical result.
    private static string Step(string canonicalParent, string segment, ref int linksFollowed)
    {
        if (segment == ".")
        {
            return canonicalParent;
        }

        if (segment == "..")
        {
            // The parent is canonical, so its textual parent is its real parent.
            return Path.GetDirectoryName(canonicalParent) ?? canonicalParent;
        }

        var path = Path.Combine(canonicalParent, segment);
        var target = ReadLinkTarget(path);
        if (target is null)
        {
            return path;
        }

        if (++linksFollowed > MaxLinksFollowed)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "The path goes through too many symbolic links.");
        }

        // A link target can itself go through other links, so it is resolved
        // component by component rather than trusted as written.
        return Path.IsPathFullyQualified(target)
            ? Canonicalize(target, ref linksFollowed)
            : Walk(canonicalParent, target, ref linksFollowed);
    }

    private static string? ReadLinkTarget(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget ?? RejectUnreadableLink(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Nothing exists at the path, so there is no link to follow.
            return null;
        }
        catch (IOException ex)
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "A symbolic link in the path cannot be resolved.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new FileManagerException(FileManagerError.AccessDenied, "Access to the path is denied.", ex);
        }
    }

    // The runtime reports a link it cannot read as "not a link". Trusting that
    // would let the link through unchecked, so anything that still looks like a
    // link is refused.
    private static string? RejectUnreadableLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new FileManagerException(FileManagerError.InvalidPath, "A symbolic link in the path cannot be resolved.");
        }

        return null;
    }
}
