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
    /// The number of live tickets kept before the ones closest to expiry are dropped.
    /// </summary>
    internal const int MaxTickets = 1000;

    private readonly Lock _issueGate = new();
    private readonly ConcurrentDictionary<string, Entry> _tickets = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;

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
    /// <returns>The new ticket.</returns>
    public DownloadTicket Issue(string rootId, string relativePath)
    {
        lock (_issueGate)
        {
            var now = _timeProvider.GetUtcNow();
            RemoveExpired(now);
            while (_tickets.Count >= MaxTickets)
            {
                _tickets.TryRemove(_tickets.MinBy(pair => pair.Value.Expires));
            }

            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var expires = now + Lifetime;
            _tickets[token] = new Entry(rootId, relativePath, expires);
            return new DownloadTicket(token, expires);
        }
    }

    /// <summary>
    /// Looks up the file a ticket was issued for. Tickets stay usable until they
    /// expire so that ranged and resumed downloads keep working.
    /// </summary>
    /// <param name="ticket">The ticket token.</param>
    /// <returns>The root identifier and relative path the ticket grants access to.</returns>
    /// <exception cref="FileManagerException">The ticket is unknown or expired.</exception>
    public (string RootId, string RelativePath) Redeem(string ticket)
    {
        if (_tickets.TryGetValue(ticket, out var entry) && entry.Expires > _timeProvider.GetUtcNow())
        {
            return (entry.RootId, entry.RelativePath);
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

    private sealed record Entry(string RootId, string RelativePath, DateTimeOffset Expires);
}
