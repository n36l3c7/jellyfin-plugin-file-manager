using System;
using Jellyfin.Plugin.FileManager.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.FileManager.Api;

/// <summary>
/// Translates <see cref="FileManagerException"/> into HTTP problem responses.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class FileManagerExceptionFilterAttribute : ExceptionFilterAttribute
{
    /// <inheritdoc />
    public override void OnException(ExceptionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Exception is not FileManagerException exception)
        {
            return;
        }

        var status = ToStatusCode(exception.Error);
        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = status,
            Title = exception.Error.ToString(),
            Detail = exception.Message,
        })
        {
            StatusCode = status,
        };
        context.ExceptionHandled = true;
    }

    private static int ToStatusCode(FileManagerError error) => error switch
    {
        FileManagerError.RootNotFound or FileManagerError.NotFound or FileManagerError.TicketInvalid => StatusCodes.Status404NotFound,
        FileManagerError.OutsideRoot or FileManagerError.AccessDenied => StatusCodes.Status403Forbidden,
        FileManagerError.RootUnavailable
            or FileManagerError.AlreadyExists
            or FileManagerError.TrashUnavailable
            or FileManagerError.IoError
            or FileManagerError.Modified
            or FileManagerError.Cancelled => StatusCodes.Status409Conflict,
        FileManagerError.Unsupported => StatusCodes.Status415UnsupportedMediaType,
        FileManagerError.TooLarge => StatusCodes.Status413PayloadTooLarge,
        _ => StatusCodes.Status400BadRequest,
    };
}
