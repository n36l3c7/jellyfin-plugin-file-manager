using System;
using System.Collections.Generic;
using System.Threading;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// A running archive download. Its ticket cannot be used again until this is disposed.
/// </summary>
public sealed class ArchiveLease : IDisposable
{
    private Action? _release;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArchiveLease"/> class.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The path relative to the root.</param>
    /// <param name="paths">The paths of a selection, or null for a single item.</param>
    /// <param name="release">Makes the ticket usable again.</param>
    internal ArchiveLease(string rootId, string relativePath, IReadOnlyList<string>? paths, Action release)
    {
        Paths = paths;
        RootId = rootId;
        RelativePath = relativePath;
        _release = release;
    }

    /// <summary>
    /// Gets the identifier of the root the ticket grants access to.
    /// </summary>
    public string RootId { get; }

    /// <summary>
    /// Gets the path the ticket grants access to, relative to the root. Empty for a selection.
    /// </summary>
    public string RelativePath { get; }

    /// <summary>
    /// Gets the paths of the selection the ticket grants access to, or null for a single item.
    /// </summary>
    public IReadOnlyList<string>? Paths { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        // Only once: the ticket may already be in use by another download.
        Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
