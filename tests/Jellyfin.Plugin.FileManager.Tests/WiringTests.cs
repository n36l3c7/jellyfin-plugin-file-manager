using System;
using System.IO;
using Jellyfin.Plugin.FileManager.Api;
using Jellyfin.Plugin.FileManager.Configuration;
using Jellyfin.Plugin.FileManager.ScheduledTasks;
using Jellyfin.Plugin.FileManager.Services;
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
        var controller = ActivatorUtilities.CreateInstance<FileManagerController>(services);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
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
            () => new PluginConfiguration { MaxUploadSizeMiB = configured, TrashRetentionDays = configured });

        Assert.Equal(expectedBytes, settings.MaxUploadSizeBytes);
        Assert.Equal(Math.Max(0, configured), settings.TrashRetentionDays);
    }

    [Fact]
    public void Configuration_Defaults()
    {
        var configuration = new PluginConfiguration();

        Assert.Equal(30, configuration.TrashRetentionDays);
        Assert.Equal(0, configuration.MaxUploadSizeMiB);
    }

    private static ServiceProvider CreateServices(params RootFolder[] roots)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new PluginServiceRegistrator().RegisterServices(services, null!);
        var provider = new FakeRootProvider();
        provider.Roots.AddRange(roots);
        services.AddSingleton<IRootProvider>(provider);
        return services.BuildServiceProvider();
    }
}
