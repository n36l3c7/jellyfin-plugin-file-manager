using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;

namespace Jellyfin.Plugin.FileManager.Services;

/// <summary>
/// Issues and redeems short-lived download tickets. A ticket lets the browser
/// download a file with a plain link, which streams to disk instead of being
/// buffered in memory, without putting the session token in the URL.
/// </summary>
public sealed class DownloadTicketStore
{
    /// <summary>
    /// How long a ticket stays valid. Long enough to start and resume a download,
    /// short enough to make a leaked URL useless.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a preview ticket stays valid. Long enough to pause a video and resume it later.
    /// </summary>
    public static readonly TimeSpan InlineLifetime = TimeSpan.FromHours(6);

    /// <summary>
    /// The number of live tickets kept before the oldest ones are dropped.
    /// </summary>
    internal const int MaxTickets = 1000;

    private readonly Lock _issueGate = new();
    private readonly ConcurrentDictionary<string, Entry> _tickets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _activeArchives = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    private long _issued;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadTicketStore"/> class.
    /// </summary>
    /// <param name="timeProvider">The clock used for expiry.</param>
    public DownloadTicketStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Issues a ticket for a file.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The file path relative to the root.</param>
    /// <param name="inline">Whether the file is shown in the browser instead of being saved.</param>
    /// <returns>The new ticket.</returns>
    public DownloadTicket Issue(string rootId, string relativePath, bool inline = false)
    {
        return Issue(rootId, relativePath, inline ? Kind.Inline : Kind.Attachment);
    }

    /// <summary>
    /// Issues a ticket to download a file or folder as an archive. It is not valid for plain downloads.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="relativePath">The path relative to the root.</param>
    /// <returns>The new ticket.</returns>
    public DownloadTicket IssueArchive(string rootId, string relativePath)
    {
        return Issue(rootId, relativePath, Kind.Archive);
    }

    /// <summary>
    /// Issues a ticket to download several files and folders as one archive.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="paths">The paths relative to the root.</param>
    /// <returns>The new ticket.</returns>
    public DownloadTicket IssueArchive(string rootId, IReadOnlyList<string> paths)
    {
        return Issue(rootId, string.Empty, Kind.Archive, [.. paths]);
    }

    /// <summary>
    /// Looks up the file a ticket was issued for. Tickets stay usable until they
    /// expire so that ranged and resumed downloads keep working.
    /// </summary>
    /// <param name="ticket">The ticket token.</param>
    /// <returns>The root identifier and relative path the ticket grants access to, and whether the file is shown inline.</returns>
    /// <exception cref="FileManagerException">The ticket is unknown, expired or meant for an archive.</exception>
    public (string RootId, string RelativePath, bool Inline) Redeem(string ticket)
    {
        var entry = Find(ticket, archive: false);
        return (entry.RootId, entry.RelativePath, entry.Kind == Kind.Inline);
    }

    /// <summary>
    /// Looks up the file or folder an archive ticket was issued for. Creating an
    /// archive is expensive, so each ticket only allows one download at a time.
    /// </summary>
    /// <param name="ticket">The ticket token.</param>
    /// <returns>The download, which blocks the ticket until it is disposed.</returns>
    /// <exception cref="FileManagerException">The ticket is unknown, expired, in use or not meant for an archive.</exception>
    public ArchiveLease RedeemArchive(string ticket)
    {
        var entry = Find(ticket, archive: true);
        return _activeArchives.TryAdd(ticket, true)
            ? new ArchiveLease(entry.RootId, entry.RelativePath, entry.Paths, () => _activeArchives.TryRemove(ticket, out _))
            : throw Invalid();
    }

    private DownloadTicket Issue(string rootId, string relativePath, Kind kind, IReadOnlyList<string>? paths = null)
    {
        lock (_issueGate)
        {
            var now = _timeProvider.GetUtcNow();
            RemoveExpired(now);
            while (_tickets.Count >= MaxTickets)
            {
                // By age rather than expiry: otherwise long-lived preview tickets
                // would push out every download that is just starting.
                _tickets.TryRemove(_tickets.MinBy(pair => pair.Value.Number));
            }

            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var expires = now + (kind == Kind.Inline ? InlineLifetime : Lifetime);
            _tickets[token] = new Entry(rootId, relativePath, kind, expires, ++_issued, paths);
            return new DownloadTicket(token, expires);
        }
    }

    private Entry Find(string ticket, bool archive)
    {
        return _tickets.TryGetValue(ticket, out var entry)
            && entry.Expires > _timeProvider.GetUtcNow()
            && (entry.Kind == Kind.Archive) == archive
                ? entry
                : throw Invalid();
    }

    private static FileManagerException Invalid()
    {
        return new FileManagerException(FileManagerError.TicketInvalid, "The download link is invalid or has expired.");
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var pair in _tickets)
        {
            if (pair.Value.Expires <= now)
            {
                _tickets.TryRemove(pair);
            }
        }
    }

    private enum Kind
    {
        Attachment,
        Inline,
        Archive,
    }

    private sealed record Entry(string RootId, string RelativePath, Kind Kind, DateTimeOffset Expires, long Number, IReadOnlyList<string>? Paths);
}
