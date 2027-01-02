using System.Collections.Generic;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Several validated files and folders of one root that go into one archive.
/// </summary>
/// <param name="RootId">The root identifier.</param>
/// <param name="Name">The name of the archive without extension.</param>
/// <param name="Items">The items, none inside another, each with its name in the archive.</param>
public sealed record ArchiveSelection(string RootId, string Name, IReadOnlyList<(ResolvedPath Source, string EntryName)> Items);
