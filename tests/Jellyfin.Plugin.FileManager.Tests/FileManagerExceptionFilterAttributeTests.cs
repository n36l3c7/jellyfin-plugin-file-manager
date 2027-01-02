using System;
using Jellyfin.Plugin.FileManager.Api;
using Jellyfin.Plugin.FileManager.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class FileManagerExceptionFilterAttributeTests
{
    [Theory]
    [InlineData(FileManagerError.RootNotFound, 404)]
    [InlineData(FileManagerError.RootUnavailable, 409)]
    [InlineData(FileManagerError.InvalidPath, 400)]
    [InlineData(FileManagerError.OutsideRoot, 403)]
    [InlineData(FileManagerError.NotFound, 404)]
    [InlineData(FileManagerError.NotADirectory, 400)]
    [InlineData(FileManagerError.NotAFile, 400)]
    [InlineData(FileManagerError.AccessDenied, 403)]
    [InlineData(FileManagerError.TicketInvalid, 404)]
    [InlineData(FileManagerError.InvalidName, 400)]
    [InlineData(FileManagerError.AlreadyExists, 409)]
    [InlineData(FileManagerError.TooLarge, 413)]
    [InlineData(FileManagerError.TrashUnavailable, 409)]
    [InlineData(FileManagerError.IoError, 409)]
    [InlineData(FileManagerError.Unsupported, 415)]
    [InlineData(FileManagerError.Modified, 409)]
    [InlineData(FileManagerError.Cancelled, 409)]
    public void OnException_FileManagerError_MapsToProblem(FileManagerError error, int status)
    {
        var context = CreateContext(new FileManagerException(error, "reason"));

        new FileManagerExceptionFilterAttribute().OnException(context);

        Assert.True(context.ExceptionHandled);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(status, result.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal(status, problem.Status);
        Assert.Equal(error.ToString(), problem.Title);
        Assert.Equal("reason", problem.Detail);
    }

    [Fact]
    public void OnException_OtherException_IsLeftUnhandled()
    {
        var context = CreateContext(new InvalidOperationException());

        new FileManagerExceptionFilterAttribute().OnException(context);

        Assert.False(context.ExceptionHandled);
        Assert.Null(context.Result);
    }

    private static ExceptionContext CreateContext(Exception exception)
    {
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        return new ExceptionContext(action, []) { Exception = exception };
    }
}
