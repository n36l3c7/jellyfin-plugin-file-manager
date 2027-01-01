using System;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.FileManager;

/// <summary>
/// Registers the plugin services with the server container.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<IRootProvider, PluginRootProvider>();
        serviceCollection.AddSingleton<FileBrowserService>();
        serviceCollection.AddSingleton(_ => new DownloadTicketStore(TimeProvider.System));
    }
}
