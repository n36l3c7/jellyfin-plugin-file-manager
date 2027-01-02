using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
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
    private readonly FileOperationsService _operations;
    private readonly TrashService _trash;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileManagerController"/> class.
    /// </summary>
    /// <param name="browser">The read-only file service.</param>
    /// <param name="tickets">The download ticket store.</param>
    /// <param name="operations">The service that changes files.</param>
    /// <param name="trash">The trash.</param>
    public FileManagerController(
        FileBrowserService browser,
        DownloadTicketStore tickets,
        FileOperationsService operations,
        TrashService trash)
    {
        _browser = browser;
        _tickets = tickets;
        _operations = operations;
        _trash = trash;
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
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Download([FromRoute, Required] string ticket)
    {
        var (rootId, relativePath) = _tickets.Redeem(ticket);

        // Resolved again on every request: the root or the file may have changed
        // since the ticket was issued.
        var (file, content) = _browser.OpenFile(rootId, relativePath);

        // The URL is a credential: no cache may keep the response past the ticket lifetime.
        Response.Headers.CacheControl = "no-store, private";
        Response.Headers.XContentTypeOptions = "nosniff";

        // Named after the requested entry, which differs from the real file for links.
        // The modification time lets browsers resume an interrupted download.
        var downloadName = file.RelativePath[(file.RelativePath.LastIndexOf('/') + 1)..];
        return new FileStreamResult(content, MediaTypeNames.Application.Octet)
        {
            FileDownloadName = downloadName,
            LastModified = System.IO.File.GetLastWriteTimeUtc(content.SafeFileHandle),
            EnableRangeProcessing = true,
        };
    }

    /// <summary>
    /// Creates a folder.
    /// </summary>
    /// <param name="request">The folder to create.</param>
    /// <returns>The new folder.</returns>
    [HttpPost("Folders")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<FileEntry> CreateFolder([FromBody, Required] CreateFolderRequest request)
    {
        return Ok(_operations.CreateFolder(request.RootId, request.Path, request.Name));
    }

    /// <summary>
    /// Renames a file or folder.
    /// </summary>
    /// <param name="request">The item and its new name.</param>
    /// <returns>The renamed item.</returns>
    [HttpPost("Items/Rename")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<FileEntry> RenameItem([FromBody, Required] RenameRequest request)
    {
        return Ok(_operations.Rename(request.RootId, request.Path, request.NewName));
    }

    /// <summary>
    /// Moves a file or folder into another folder.
    /// </summary>
    /// <param name="request">The item and its destination.</param>
    /// <param name="cancellationToken">Signals that the client disconnected.</param>
    /// <returns>The moved item.</returns>
    [HttpPost("Items/Move")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TransferResult>> MoveItem(
        [FromBody, Required] TransferRequest request,
        CancellationToken cancellationToken)
    {
        return Ok(await _operations.MoveAsync(
            request.RootId,
            request.Path,
            request.DestinationRootId,
            request.DestinationPath,
            request.KeepBoth,
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Copies a file or folder into another folder.
    /// </summary>
    /// <param name="request">The item and its destination.</param>
    /// <param name="cancellationToken">Signals that the client disconnected.</param>
    /// <returns>The copied item.</returns>
    [HttpPost("Items/Copy")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TransferResult>> CopyItem(
        [FromBody, Required] TransferRequest request,
        CancellationToken cancellationToken)
    {
        return Ok(await _operations.CopyAsync(
            request.RootId,
            request.Path,
            request.DestinationRootId,
            request.DestinationPath,
            request.KeepBoth,
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Deletes a file or folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The item path relative to the root.</param>
    /// <param name="permanent">Whether to delete for good instead of moving to the trash.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Items")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult DeleteItem(
        [FromQuery, Required] string rootId,
        [FromQuery, Required] string path,
        [FromQuery] bool permanent = false)
    {
        _operations.Delete(rootId, path, permanent);
        return NoContent();
    }

    /// <summary>
    /// Uploads a file. The request body is the raw file contents.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The destination folder path relative to the root. Omit for the root itself.</param>
    /// <param name="name">The file name.</param>
    /// <param name="keepBoth">Whether to pick a free name when the name is taken.</param>
    /// <returns>The stored file.</returns>
    [HttpPost("Uploads")]
    [Consumes(MediaTypeNames.Application.Octet)]
    [DisableRequestSizeLimit]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<FileEntry>> Upload(
        [FromQuery, Required] string rootId,
        [FromQuery] string? path,
        [FromQuery, Required] string name,
        [FromQuery] bool keepBoth = false)
    {
        return Ok(await _operations.UploadAsync(
            rootId,
            path,
            name,
            keepBoth,
            Request.Body,
            Request.ContentLength,
            HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>
    /// Lists the trash of a root, most recently deleted first.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <returns>The items.</returns>
    [HttpGet("Trash")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<IReadOnlyList<TrashItem>> GetTrash([FromQuery, Required] string rootId)
    {
        return Ok(_trash.List(rootId));
    }

    /// <summary>
    /// Restores an item from the trash to its original folder.
    /// </summary>
    /// <param name="id">The item identifier.</param>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="keepBoth">Whether to pick a free name when the original name is taken.</param>
    /// <returns>The restored item.</returns>
    [HttpPost("Trash/{id}/Restore")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<FileEntry> RestoreTrashItem(
        [FromRoute, Required] string id,
        [FromQuery, Required] string rootId,
        [FromQuery] bool keepBoth = false)
    {
        return Ok(_trash.Restore(rootId, id, keepBoth));
    }

    /// <summary>
    /// Permanently deletes an item from the trash.
    /// </summary>
    /// <param name="id">The item identifier.</param>
    /// <param name="rootId">The root identifier.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Trash/{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult PurgeTrashItem([FromRoute, Required] string id, [FromQuery, Required] string rootId)
    {
        _trash.Purge(rootId, id);
        return NoContent();
    }

    /// <summary>
    /// Permanently deletes everything in the trash of a root.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Trash")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult EmptyTrash([FromQuery, Required] string rootId)
    {
        _trash.Empty(rootId);
        return NoContent();
    }
}
