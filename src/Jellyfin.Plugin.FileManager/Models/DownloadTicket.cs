using System;

namespace Jellyfin.Plugin.FileManager.Models;

/// <summary>
/// A short-lived token that allows downloading one file without an authorization header.
/// </summary>
/// <param name="Ticket">The opaque token to pass to the download endpoint.</param>
/// <param name="Expires">The moment the token stops working, in UTC.</param>
public sealed record DownloadTicket(string Ticket, DateTimeOffset Expires);
