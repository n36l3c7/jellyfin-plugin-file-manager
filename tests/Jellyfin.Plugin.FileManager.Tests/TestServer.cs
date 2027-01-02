using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.FileManager.Api;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Drawing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Plugin.FileManager.Tests;

/// <summary>
/// Runs the endpoints on the real web server, with every client being an administrator.
/// </summary>
internal static class TestServer
{
    public static async Task<WebApplication> StartAsync(IRootProvider roots, string cachePath, Action<IServiceCollection> configure)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(FileManagerController).Assembly);
        builder.Services.AddAuthorization(options =>
            options.AddPolicy(Policies.RequiresElevation, policy => policy.RequireAssertion(_ => true)));
        new PluginServiceRegistrator().RegisterServices(builder.Services, null!);
        builder.Services.AddSingleton(roots);
        builder.Services.AddSingleton(FakePaths.Create(cachePath));
        builder.Services.AddSingleton(FakeLibraryManager.Create(() => { }));
        builder.Services.AddSingleton<IImageEncoder>(new FakeImageEncoder());
        configure(builder.Services);

        var server = builder.Build();
        server.UseAuthorization();
        server.MapControllers();
        await server.StartAsync(TestContext.Current.CancellationToken);
        return server;
    }

    public static Uri AddressOf(WebApplication server)
    {
        return new Uri(server.Urls.Single() + "/FileManager/");
    }
}
