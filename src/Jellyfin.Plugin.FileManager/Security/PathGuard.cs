using System;
using System.IO;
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
    /// The total number of symbolic links followed while resolving one path before
    /// it is rejected, matching the limit the Linux kernel applies.
    /// </summary>
    private const int MaxLinksFollowed = 40;

    /// <summary>
    /// The longest relative path accepted from a client, in characters.
    /// </summary>
    private const int MaxRelativePathLength = 4096;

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

        var segments = SplitSegments(relativePath);
        var linksFollowed = 0;
        var realRoot = ResolveRoot(root, ref linksFollowed);

        var current = realRoot;
        foreach (var segment in segments)
        {
            // Checking after every step keeps the guard from probing the file
            // system outside the root while it follows a chain of links.
            current = Step(current, segment, ref linksFollowed);
            if (!IsWithin(realRoot, current))
            {
                throw new FileManagerException(FileManagerError.OutsideRoot, "The path leaves its root folder.");
            }
        }

        return new ResolvedPath(root.Id, string.Join('/', segments), current);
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
            if (segment is "." or ".." || segment.IndexOfAny(InvalidSegmentChars) >= 0)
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
