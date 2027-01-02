using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.FileManager.Api;

/// <summary>
/// File manager endpoints. Everything requires an administrator session except
/// the ticket-based downloads, which are authorized by the ticket itself.
/// </summary>
[ApiController]
[Route("FileManager")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
[FileManagerExceptionFilter]
public class FileManagerController : ControllerBase
{
    /// <summary>
    /// The largest request accepted to save a text file. Escaping makes the text
    /// take up to six times its size in JSON.
    /// </summary>
    private const long MaxSaveRequestBytes = 8 * 1024 * 1024;

    private readonly FileBrowserService _browser;
    private readonly DownloadTicketStore _tickets;
    private readonly FileOperationsService _operations;
    private readonly TrashService _trash;
    private readonly TextFileService _text;
    private readonly SearchService _search;
    private readonly ArchiveDownloadService _archives;
    private readonly ArchiveExtractionService _extraction;
    private readonly ThumbnailService _thumbnails;
    private readonly OperationStore _running;
    private readonly ILibraryScanScheduler _scans;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileManagerController"/> class.
    /// </summary>
    /// <param name="browser">The read-only file service.</param>
    /// <param name="tickets">The download ticket store.</param>
    /// <param name="operations">The service that changes files.</param>
    /// <param name="trash">The trash.</param>
    /// <param name="text">The text file service.</param>
    /// <param name="search">The search service.</param>
    /// <param name="archives">The service that creates archives.</param>
    /// <param name="extraction">The service that extracts archives.</param>
    /// <param name="thumbnails">The service that creates thumbnails.</param>
    /// <param name="running">The operations that can be followed and cancelled.</param>
    /// <param name="scans">The library scans.</param>
    public FileManagerController(
        FileBrowserService browser,
        DownloadTicketStore tickets,
        FileOperationsService operations,
        TrashService trash,
        TextFileService text,
        SearchService search,
        ArchiveDownloadService archives,
        ArchiveExtractionService extraction,
        ThumbnailService thumbnails,
        OperationStore running,
        ILibraryScanScheduler scans)
    {
        _browser = browser;
        _tickets = tickets;
        _operations = operations;
        _trash = trash;
        _text = text;
        _search = search;
        _archives = archives;
        _extraction = extraction;
        _thumbnails = thumbnails;
        _running = running;
        _scans = scans;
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
    /// Reports the free and total space of the volume that holds a folder.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The folder path relative to the root. Omit for the root itself.</param>
    /// <returns>The space of the volume.</returns>
    [HttpGet("Space")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<VolumeSpace> GetSpace([FromQuery, Required] string rootId, [FromQuery] string? path)
    {
        return Ok(_browser.GetSpace(rootId, path));
    }

    /// <summary>
    /// Searches a folder and everything below it for names containing a text. Symbolic links are not followed.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The folder path relative to the root. Omit for the root itself.</param>
    /// <param name="query">The text to look for, ignoring case.</param>
    /// <param name="limit">The largest number of entries to return, at most 1000.</param>
    /// <param name="cancellationToken">Signals that the client disconnected.</param>
    /// <returns>The matching entries.</returns>
    [HttpGet("Search")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<SearchResult> Search(
        [FromQuery, Required] string rootId,
        [FromQuery] string? path,
        [FromQuery] string? query,
        [FromQuery] int limit = SearchService.DefaultLimit,
        CancellationToken cancellationToken = default)
    {
        return Ok(_search.Search(rootId, path, query, limit, cancellationToken));
    }

    /// <summary>
    /// Gets a scaled-down version of an image.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The file path relative to the root.</param>
    /// <param name="size">The largest width and height: 160, 320 or 640.</param>
    /// <param name="cancellationToken">Signals that the client disconnected.</param>
    /// <returns>The thumbnail.</returns>
    [HttpGet("Thumbnails")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult> GetThumbnail(
        [FromQuery, Required] string rootId,
        [FromQuery, Required] string path,
        [FromQuery] int size = ThumbnailService.DefaultSize,
        CancellationToken cancellationToken = default)
    {
        var thumbnail = await _thumbnails.GetAsync(rootId, path, size, cancellationToken).ConfigureAwait(false);

        Response.Headers.CacheControl = "private, no-cache";
        Response.Headers.XContentTypeOptions = "nosniff";
        return new FileContentResult(thumbnail.Content, thumbnail.ContentType)
        {
            EntityTag = new EntityTagHeaderValue('"' + thumbnail.Key + '"'),
        };
    }

    /// <summary>
    /// Reports the progress of a copy, a move or an extraction started with an operation identifier.
    /// </summary>
    /// <param name="operationId">The identifier.</param>
    /// <returns>The progress.</returns>
    [HttpGet("Operations/{operationId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<OperationStatus> GetOperation([FromRoute, Required] Guid operationId)
    {
        return Ok(_running.Get(operationId));
    }

    /// <summary>
    /// Requests the cancellation of an operation. The request that runs it then fails
    /// after removing what was written.
    /// </summary>
    /// <param name="operationId">The identifier.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Operations/{operationId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult CancelOperation([FromRoute, Required] Guid operationId)
    {
        _running.Cancel(operationId);
        return NoContent();
    }

    /// <summary>
    /// Issues a short-lived ticket to download a file, or to show it in the browser, with a plain link.
    /// </summary>
    /// <param name="request">The file to download.</param>
    /// <returns>The ticket.</returns>
    [HttpPost("DownloadTickets")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
    public ActionResult<DownloadTicket> CreateDownloadTicket([FromBody, Required] DownloadRequest request)
    {
        var file = _browser.ResolveFile(request.RootId, request.Path);
        if (request.Inline && PreviewTypes.Find(file.RelativePath) is null)
        {
            throw PreviewUnsupported();
        }

        return Ok(_tickets.Issue(file.RootId, file.RelativePath, request.Inline));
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
    [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
    public ActionResult Download([FromRoute, Required] string ticket)
    {
        var (rootId, relativePath, inline) = _tickets.Redeem(ticket);

        // Resolved again on every request: the root or the file may have changed
        // since the ticket was issued.
        var (file, content) = _browser.OpenFile(rootId, relativePath);

        // The URL is a credential: no cache may keep the response past the ticket lifetime.
        Response.Headers.CacheControl = "no-store, private";
        Response.Headers.XContentTypeOptions = "nosniff";

        // Named after the requested entry, which differs from the real file for links.
        // The modification time lets browsers resume an interrupted download.
        var downloadName = file.RelativePath[(file.RelativePath.LastIndexOf('/') + 1)..];
        var previewType = inline ? PreviewTypes.Find(downloadName) : null;
        if (previewType is not null)
        {
            // Checked on every request, because the file can change after the ticket was issued.
            try
            {
                if (FileSystemErrors.Run(() => PreviewTypes.IsPlaylist(content.SafeFileHandle)))
                {
                    throw PreviewUnsupported();
                }
            }
            catch (FileManagerException)
            {
                content.Dispose();
                throw;
            }

            // Even a file that is not what its name says cannot run anything.
            Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            var disposition = new ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(downloadName);
            Response.Headers.ContentDisposition = disposition.ToString();
        }

        return new FileStreamResult(content, previewType ?? MediaTypeNames.Application.Octet)
        {
            // A download name would turn the response into an attachment.
            FileDownloadName = previewType is null ? downloadName : string.Empty,
            LastModified = FileTimes.ModifiedOf(content.SafeFileHandle),
            EnableRangeProcessing = true,
        };
    }

    /// <summary>
    /// Issues a short-lived ticket to download files and folders as a zip archive with a plain link.
    /// </summary>
    /// <param name="request">The file or folder, or several of them, to download.</param>
    /// <returns>The ticket.</returns>
    [HttpPost("ArchiveTickets")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public ActionResult<DownloadTicket> CreateArchiveTicket([FromBody, Required] ArchiveRequest request)
    {
        if (request.Paths is not null)
        {
            if (request.Path is not null)
            {
                throw new FileManagerException(FileManagerError.InvalidPath, "Path and Paths cannot be used together.");
            }

            var selection = _archives.ResolveSelection(request.RootId, request.Paths);
            return Ok(_tickets.IssueArchive(selection.RootId, selection.Items.Select(item => item.Source.RelativePath).ToArray()));
        }

        var (source, _) = _archives.Resolve(request.RootId, request.Path);
        return Ok(_tickets.IssueArchive(source.RootId, source.RelativePath));
    }

    /// <summary>
    /// Downloads what a ticket was issued for as a zip archive, which
    /// is created while it is sent.
    /// </summary>
    /// <param name="ticket">The ticket token.</param>
    /// <returns>The archive.</returns>
    [HttpGet("Archives/{ticket}")]
    [AllowAnonymous]
    [Produces(MediaTypeNames.Application.Zip)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DownloadArchive([FromRoute, Required] string ticket)
    {
        using var lease = _tickets.RedeemArchive(ticket);

        // Resolved again, because the root or the items may have changed since the ticket was issued.
        ResolvedPath? source = null;
        ArchiveSelection? selection = null;
        string name;
        if (lease.Paths is null)
        {
            (source, name) = _archives.Resolve(lease.RootId, lease.RelativePath);
        }
        else
        {
            selection = _archives.ResolveSelection(lease.RootId, lease.Paths, skipMissing: true);
            name = selection.Name;
        }

        // The URL is a credential: no cache may keep the response past the ticket lifetime.
        Response.Headers.CacheControl = "no-store, private";
        Response.Headers.XContentTypeOptions = "nosniff";
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(name + ".zip");
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.ContentType = MediaTypeNames.Application.Zip;

        try
        {
            var writing = selection is null
                ? _archives.WriteAsync(source!, name, Response.Body, HttpContext.RequestAborted)
                : _archives.WriteAsync(selection, Response.Body, HttpContext.RequestAborted);
            await writing.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            // The client is gone.
        }
        catch (FileManagerException) when (!Response.HasStarted)
        {
            // The error is sent instead, and it is not a file.
            Response.Headers.ContentDisposition = default;
            Response.ContentType = null;
            throw;
        }
        catch (Exception) when (Response.HasStarted)
        {
            // Breaking the connection is the only way left to tell the client
            // that the archive is incomplete.
            HttpContext.Abort();
        }

        return new EmptyResult();
    }

    /// <summary>
    /// Extracts a zip archive into a new folder named after it.
    /// </summary>
    /// <param name="request">The archive and the folder in which the new folder is created.</param>
    /// <param name="operationId">An identifier chosen by the client to follow and cancel the operation. Omit if not needed.</param>
    /// <param name="cancellationToken">Signals that the client disconnected.</param>
    /// <returns>The new folder.</returns>
    [HttpPost("Archives/Extract")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<TransferResult>> ExtractArchive(
        [FromBody, Required] TransferRequest request,
        [FromQuery] Guid? operationId,
        CancellationToken cancellationToken)
    {
        return Changed(await _running.RunAsync(
            operationId,
            OperationKind.Extract,
            (progress, cancellation) => _extraction.ExtractAsync(
                request.RootId,
                request.Path,
                request.DestinationRootId,
                request.DestinationPath,
                request.KeepBoth,
                cancellation,
                progress),
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Queues a scan of the media library.
    /// </summary>
    /// <returns>No content.</returns>
    [HttpPost("LibraryScan")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult ScanLibrary()
    {
        _scans.ScanNow();
        return NoContent();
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
        return Changed(_operations.CreateFolder(request.RootId, request.Path, request.Name));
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
        return Changed(_operations.Rename(request.RootId, request.Path, request.NewName));
    }

    /// <summary>
    /// Moves a file or folder into another folder.
    /// </summary>
    /// <param name="request">The item and its destination.</param>
    /// <param name="operationId">An identifier chosen by the client to follow and cancel the operation. Omit if not needed.</param>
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
        [FromQuery] Guid? operationId,
        CancellationToken cancellationToken)
    {
        return Changed(await _running.RunAsync(
            operationId,
            OperationKind.Move,
            (progress, cancellation) => _operations.MoveAsync(
                request.RootId,
                request.Path,
                request.DestinationRootId,
                request.DestinationPath,
                request.KeepBoth,
                cancellation,
                progress),
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Copies a file or folder into another folder.
    /// </summary>
    /// <param name="request">The item and its destination.</param>
    /// <param name="operationId">An identifier chosen by the client to follow and cancel the operation. Omit if not needed.</param>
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
        [FromQuery] Guid? operationId,
        CancellationToken cancellationToken)
    {
        return Changed(await _running.RunAsync(
            operationId,
            OperationKind.Copy,
            (progress, cancellation) => _operations.CopyAsync(
                request.RootId,
                request.Path,
                request.DestinationRootId,
                request.DestinationPath,
                request.KeepBoth,
                cancellation,
                progress),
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
        _scans.NotifyChanged();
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
        return Changed(await _operations.UploadAsync(
            rootId,
            path,
            name,
            keepBoth,
            Request.Body,
            Request.ContentLength,
            HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>
    /// Reads a small UTF-8 text file for editing.
    /// </summary>
    /// <param name="rootId">The root identifier.</param>
    /// <param name="path">The file path relative to the root.</param>
    /// <returns>The file contents.</returns>
    [HttpGet("Text")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
    public ActionResult<TextFile> GetText([FromQuery, Required] string rootId, [FromQuery, Required] string path)
    {
        return Ok(_text.Read(rootId, path));
    }

    /// <summary>
    /// Saves an existing text file, unless it was changed since the client read it.
    /// </summary>
    /// <param name="request">The file and its new contents.</param>
    /// <returns>The saved file.</returns>
    [HttpPut("Text")]
    [RequestSizeLimit(MaxSaveRequestBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
    public ActionResult<FileEntry> SaveText([FromBody, Required] SaveTextRequest request)
    {
        // Validation has already rejected requests without these values.
        return Changed(_text.Save(request.RootId, request.Path, request.Content!, request.ExpectedModified!.Value));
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
        return Changed(_trash.Restore(rootId, id, keepBoth));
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

    // Returns the result of a successful change, which the library does not know about yet.
    private OkObjectResult Changed(object result)
    {
        _scans.NotifyChanged();
        return Ok(result);
    }

    private static FileManagerException PreviewUnsupported()
    {
        return new FileManagerException(FileManagerError.Unsupported, "This file type cannot be previewed.");
    }
}
