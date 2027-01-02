using System;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.FileManager.Api;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.Models;
using Jellyfin.Plugin.FileManager.ScheduledTasks;
using Jellyfin.Plugin.FileManager.Security;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Controller.Drawing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

public sealed class WiringTests
{
    [Fact]
    public void RegisteredServices_SatisfyTheControllerAndTheTask()
    {
        using var services = CreateServices();

        Assert.NotNull(ActivatorUtilities.CreateInstance<FileManagerController>(services));
        Assert.NotNull(ActivatorUtilities.CreateInstance<TrashPurgeTask>(services));
    }

    [Fact]
    public void Download_StreamsTheFileWithRangeSupport()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("dir/file.txt", "hello");
        using var services = CreateServices(new RootFolder { Id = "media", Path = temp.Path });
        var controller = CreateController(services);
        var ticket = services.GetRequiredService<DownloadTicketStore>().Issue("media", "dir/file.txt");

        var result = Assert.IsType<FileStreamResult>(controller.Download(ticket.Ticket));

        using var reader = new StreamReader(result.FileStream);
        Assert.Equal("hello", reader.ReadToEnd());
        Assert.Equal("application/octet-stream", result.ContentType);
        Assert.Equal("file.txt", result.FileDownloadName);
        Assert.True(result.EnableRangeProcessing);
        Assert.NotNull(result.LastModified);
        Assert.Equal("no-store, private", controller.Response.Headers.CacheControl);
        Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(5000, 5242880000)]
    public void Settings_ConvertAndClampValues(int configured, long expectedBytes)
    {
        var settings = new PluginSettings(
            () => new PluginConfiguration
            {
                MaxUploadSizeMiB = configured,
                MaxExtractSizeMiB = configured,
                TrashRetentionDays = configured,
                ScanLibraryAfterChanges = configured > 0,
            });

        Assert.Equal(expectedBytes, settings.MaxUploadSizeBytes);
        Assert.Equal(expectedBytes, settings.MaxExtractSizeBytes);
        Assert.Equal(configured > 0, settings.ScanLibraryAfterChanges);
        Assert.Equal(Math.Max(0, configured), settings.TrashRetentionDays);
    }

    [Fact]
    public void Configuration_Defaults()
    {
        var configuration = new PluginConfiguration();

        Assert.Equal(30, configuration.TrashRetentionDays);
        Assert.Equal(0, configuration.MaxUploadSizeMiB);
        Assert.Equal(51200, configuration.MaxExtractSizeMiB);
        Assert.True(configuration.ScanLibraryAfterChanges);
    }

    [Theory]
    [InlineData("a.jpg", "image/jpeg")]
    [InlineData("a.JPEG", "image/jpeg")]
    [InlineData("a.png", "image/png")]
    [InlineData("a.gif", "image/gif")]
    [InlineData("a.webp", "image/webp")]
    [InlineData("a.bmp", "image/bmp")]
    [InlineData("a.avif", "image/avif")]
    [InlineData("a.mp4", "video/mp4")]
    [InlineData("a.m4v", "video/mp4")]
    [InlineData("a.webm", "video/webm")]
    [InlineData("a.html.MKV", "video/x-matroska")]
    [InlineData("a.mov", "video/quicktime")]
    [InlineData("a.mp3", "audio/mpeg")]
    [InlineData("a.flac", "audio/flac")]
    [InlineData("a.ogg", "audio/ogg")]
    [InlineData("a.oga", "audio/ogg")]
    [InlineData("a.opus", "audio/ogg")]
    [InlineData("a.m4a", "audio/mp4")]
    [InlineData("a.wav", "audio/wav")]
    [InlineData("a.aac", "audio/aac")]
    public void InlineTicket_ShowsWhitelistedTypes(string name, string contentType)
    {
        using var temp = new TempDirectory();
        temp.CreateFile(name);
        using var services = CreateServices(new RootFolder { Id = "media", Path = temp.Path });
        var controller = CreateController(services);

        var issued = controller.CreateDownloadTicket(new DownloadRequest { RootId = "media", Path = name, Inline = true });
        var ticket = Assert.IsType<DownloadTicket>(Assert.IsType<OkObjectResult>(issued.Result).Value);
        var result = Assert.IsType<FileStreamResult>(controller.Download(ticket.Ticket));
        using var stream = result.FileStream;

        Assert.Equal(contentType, result.ContentType);
        Assert.Empty(result.FileDownloadName);
        Assert.True(result.EnableRangeProcessing);
        Assert.StartsWith("inline;", controller.Response.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);
        Assert.Equal("sandbox; default-src 'none'", controller.Response.Headers.ContentSecurityPolicy);
        Assert.Equal("no-store, private", controller.Response.Headers.CacheControl);
        Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions);
    }

    [Theory]
    [InlineData("a.svg")]
    [InlineData("a.html")]
    [InlineData("a.png.htm")]
    [InlineData("a.xml")]
    [InlineData("a.pdf")]
    [InlineData("a.js")]
    [InlineData("png")]
    [InlineData(".hidden")]
    public void InlineTicket_RefusesOtherTypes(string name)
    {
        using var temp = new TempDirectory();
        temp.CreateFile(name);
        using var services = CreateServices(new RootFolder { Id = "media", Path = temp.Path });
        var controller = CreateController(services);

        var exception = Assert.Throws<FileManagerException>(
            () => controller.CreateDownloadTicket(new DownloadRequest { RootId = "media", Path = name, Inline = true }));
        Assert.Equal(FileManagerError.Unsupported, exception.Error);

        // Should such a ticket exist anyway, the file is still only offered as a download.
        var ticket = services.GetRequiredService<DownloadTicketStore>().Issue("media", name, inline: true);
        var result = Assert.IsType<FileStreamResult>(controller.Download(ticket.Ticket));
        using var stream = result.FileStream;
        Assert.Equal("application/octet-stream", result.ContentType);
        Assert.Equal(name, result.FileDownloadName);
        Assert.Empty(controller.Response.Headers.ContentDisposition.ToString());
    }

    [Theory]
    [InlineData("#EXTM3U\n", true)]
    [InlineData("\uFEFF \t\r\n#EXTM3U\n", true)]
    [InlineData("\n\n#EXTM3U", true)]
    [InlineData("", false)]
    [InlineData("#EXT", false)]
    [InlineData("ID3 #EXTM3U", false)]
    public void InlineTicket_NeverServesPlaylists(string text, bool refused)
    {
        AssertInline("film.mp4", text, refused);
        AssertInline("song.MP3", text, refused);
        AssertInline("image.png", text, refused);
    }

    [Fact]
    public void InlineTicket_RefusesEndlessLeadingWhiteSpace()
    {
        AssertInline("film.mp4", new string(' ', 100_000) + "#EXTM3U", refused: true);
    }

    [Fact]
    public void DownloadTicket_ServesPlaylistsAsAttachment()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("film.mp4", "#EXTM3U");
        using var services = CreateServices(new RootFolder { Id = "media", Path = temp.Path });
        var ticket = services.GetRequiredService<DownloadTicketStore>().Issue("media", "film.mp4");

        var result = Assert.IsType<FileStreamResult>(CreateController(services).Download(ticket.Ticket));
        using var stream = result.FileStream;

        Assert.Equal("film.mp4", result.FileDownloadName);
    }

    [Fact]
    public void SaveText_LimitsTheRequestSize()
    {
        var attribute = typeof(FileManagerController).GetMethod(nameof(FileManagerController.SaveText))!
            .GetCustomAttributesData().Single(data => data.AttributeType == typeof(RequestSizeLimitAttribute));

        Assert.Equal(8L * 1024 * 1024, attribute.ConstructorArguments.Single().Value);
    }

    [Fact]
    public void SaveTextRequest_AcceptsEmptyContentButNotMissingValues()
    {
        var request = new SaveTextRequest { RootId = "media", Path = "a", Content = string.Empty, ExpectedModified = DateTimeOffset.UnixEpoch };
        Assert.True(IsValid(request));

        request.Content = null;
        Assert.False(IsValid(request));

        request.Content = "x";
        request.ExpectedModified = null;
        Assert.False(IsValid(request));
    }

    // The content is written after the ticket was issued, which must not matter.
    private static void AssertInline(string name, string text, bool refused)
    {
        using var temp = new TempDirectory();
        temp.CreateFile(name);
        using var services = CreateServices(new RootFolder { Id = "media", Path = temp.Path });
        var ticket = services.GetRequiredService<DownloadTicketStore>().Issue("media", name, inline: true);
        temp.CreateFile(name, text);
        var controller = CreateController(services);

        if (refused)
        {
            var exception = Assert.Throws<FileManagerException>(() => controller.Download(ticket.Ticket));
            Assert.Equal(FileManagerError.Unsupported, exception.Error);

            // Fails on Windows if the refused file was left open.
            using var exclusive = new FileStream(temp.Combine(name), FileMode.Open, FileAccess.Read, FileShare.None);
            return;
        }

        var result = Assert.IsType<FileStreamResult>(controller.Download(ticket.Ticket));
        using var reader = new StreamReader(result.FileStream);
        Assert.Equal(text, reader.ReadToEnd());
    }

    private static bool IsValid(object request)
    {
        return Validator.TryValidateObject(request, new ValidationContext(request), null, validateAllProperties: true);
    }

    private static FileManagerController CreateController(ServiceProvider services)
    {
        var controller = ActivatorUtilities.CreateInstance<FileManagerController>(services);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    private static ServiceProvider CreateServices(params RootFolder[] roots)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new PluginServiceRegistrator().RegisterServices(services, null!);
        var provider = new FakeRootProvider();
        provider.Roots.AddRange(roots);
        services.AddSingleton<IRootProvider>(provider);
        services.AddSingleton(FakeLibraryManager.Create(() => { }));
        services.AddSingleton(FakePaths.Create(string.Empty));
        services.AddSingleton<IImageEncoder>(new FakeImageEncoder());
        return services.BuildServiceProvider();
    }
}
