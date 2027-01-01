using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Net.Mime;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.FileManager.Api;

/// <summary>
/// File manager endpoints. Everything requires an administrator session except
/// the ticket-based download, which is authorized by the ticket itself.
/// </summary>
[ApiController]
[Route("FileManager")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
[FileManagerExceptionFilter]
public class FileManagerController : ControllerBase
{
    private readonly FileBrowserService _browser;
    private readonly DownloadTicketStore _tickets;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileManagerController"/> class.
    /// </summary>
    /// <param name="browser">The read-only file service.</param>
    /// <param name="tickets">The download ticket store.</param>
    public FileManagerController(FileBrowserService browser, DownloadTicketStore tickets)
    {
        _browser = browser;
        _tickets = tickets;
    }

    /// <summary>
    /// Lists the configured roots.
    /// </summary>
    /// <returns>The roots.</returns>
    [HttpGet("Roots")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<RootInfo>> GetRoots()
    {
        return Ok(_browser.GetRoots());
    }

    /// <summary>
    /// Lists the contents of a folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The folder path relative to the root. Omit for the root itself.</param>
    /// <returns>The folder contents.</returns>
    [HttpGet("Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<DirectoryListing> GetItems([FromQuery, Required] string rootId, [FromQuery] string? path)
    {
        return Ok(_browser.List(rootId, path));
    }

    /// <summary>
    /// Issues a short-lived ticket to download a file with a plain link.
    /// </summary>
    /// <param name="request">The file to download.</param>
    /// <returns>The ticket.</returns>
    [HttpPost("DownloadTickets")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<DownloadTicket> CreateDownloadTicket([FromBody, Required] DownloadRequest request)
    {
        var file = _browser.ResolveFile(request.RootId, request.Path);
        return Ok(_tickets.Issue(file.RootId, file.RelativePath));
    }

    /// <summary>
    /// Downloads the file a ticket was issued for. Supports range requests.
    /// </summary>
    /// <param name="ticket">The ticket token.</param>
    /// <returns>The file contents.</returns>
    [HttpGet("Downloads/{ticket}")]
    [AllowAnonymous]
    [Produces(MediaTypeNames.Application.Octet)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Download([FromRoute, Required] string ticket)
    {
        var (rootId, relativePath) = _tickets.Redeem(ticket);

        // Resolved again on every request: the root or the file may have changed
        // since the ticket was issued.
        var file = _browser.ResolveFile(rootId, relativePath);

        // The URL is a credential: no cache may keep the response past the ticket lifetime.
        Response.Headers.CacheControl = "no-store, private";
        Response.Headers.XContentTypeOptions = "nosniff";

        // Named after the requested entry, which differs from the real file for links.
        var downloadName = file.RelativePath[(file.RelativePath.LastIndexOf('/') + 1)..];
        return PhysicalFile(
            file.FullPath,
            MediaTypeNames.Application.Octet,
            downloadName,
            enableRangeProcessing: true);
    }
}
