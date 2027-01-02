using System;
using Jellyfin.Plugin.FileManager.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        serviceCollection.AddSingleton<IPluginSettings, PluginSettings>();
        serviceCollection.TryAddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton<FileBrowserService>();
        serviceCollection.AddSingleton<TrashService>();
        serviceCollection.AddSingleton<FileOperationsService>();
        serviceCollection.AddSingleton<TextFileService>();
        serviceCollection.AddSingleton<SearchService>();
        serviceCollection.AddSingleton<ArchiveDownloadService>();
        serviceCollection.AddSingleton<ArchiveExtractionService>();
        serviceCollection.AddSingleton<ThumbnailCache>();
        serviceCollection.AddSingleton<ThumbnailService>();
        serviceCollection.AddSingleton<OperationStore>();
        serviceCollection.AddSingleton<ILibraryScanScheduler, LibraryScanScheduler>();
        serviceCollection.AddSingleton(_ => new DownloadTicketStore(TimeProvider.System));
    }
}
