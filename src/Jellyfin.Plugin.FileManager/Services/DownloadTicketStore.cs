using System;
using System.Collections.Concurrent;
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
            var expires = now + (inline ? InlineLifetime : Lifetime);
            _tickets[token] = new Entry(rootId, relativePath, inline, expires, ++_issued);
            return new DownloadTicket(token, expires);
        }
    }

    /// <summary>
    /// Looks up the file a ticket was issued for. Tickets stay usable until they
    /// expire so that ranged and resumed downloads keep working.
    /// </summary>
    /// <param name="ticket">The ticket token.</param>
    /// <returns>The root identifier and relative path the ticket grants access to, and whether the file is shown inline.</returns>
    /// <exception cref="FileManagerException">The ticket is unknown or expired.</exception>
    public (string RootId, string RelativePath, bool Inline) Redeem(string ticket)
    {
        if (_tickets.TryGetValue(ticket, out var entry) && entry.Expires > _timeProvider.GetUtcNow())
        {
            return (entry.RootId, entry.RelativePath, entry.Inline);
        }

        throw new FileManagerException(FileManagerError.TicketInvalid, "The download link is invalid or has expired.");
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

    private sealed record Entry(string RootId, string RelativePath, bool Inline, DateTimeOffset Expires, long Number);
}
