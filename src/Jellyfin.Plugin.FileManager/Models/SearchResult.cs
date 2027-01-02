using System.Collections.Generic;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// The entries found by a search.
/// </summary>
/// <param name="RootId">The identifier of the searched root.</param>
/// <param name="Path">The normalized path of the searched folder relative to the root. Empty for the root itself.</param>
/// <param name="Query">The text that was searched for, without surrounding white space.</param>
/// <param name="Entries">The matching entries, those closest to the searched folder first.</param>
/// <param name="Truncated">Whether the search stopped early, so there may be more matches.</param>
public sealed record SearchResult(string RootId, string Path, string Query, IReadOnlyList<FileEntry> Entries, bool Truncated);
