using System;
using System.Collections.Generic;
using Jellyfin.Plugin.FileManager.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.FileManager;

/// <summary>
/// The File Manager plugin.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">The server paths.</param>
    /// <param name="xmlSerializer">The configuration serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Gets the running plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "File Manager";

    /// <inheritdoc />
    public override string Description => "Browse and manage files in selected server folders from the dashboard.";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("a7c1d6f2-5b3e-4c8a-9e41-2f6d8b0c73a5");

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        var prefix = GetType().Namespace + ".Web.";

        // The settings page comes first: the plugin list links to the first page of a plugin.
        yield return new PluginPageInfo
        {
            Name = "filemanagerconfig",
            EmbeddedResourcePath = prefix + "config.html",
        };
        yield return new PluginPageInfo
        {
            Name = "filemanagerconfigjs",
            EmbeddedResourcePath = prefix + "config.js",
        };
        yield return new PluginPageInfo
        {
            Name = "filemanager",
            DisplayName = "File Manager",
            EmbeddedResourcePath = prefix + "browser.html",
            EnableInMainMenu = true,
            MenuSection = "server",
            MenuIcon = "folder",
        };
        yield return new PluginPageInfo
        {
            Name = "filemanagerjs",
            EmbeddedResourcePath = prefix + "browser.js",
        };
        yield return new PluginPageInfo
        {
            Name = "filemanageri18n",
            EmbeddedResourcePath = prefix + "i18n.js",
        };

        // One page per language in the LANGUAGES list of i18n.js.
        yield return new PluginPageInfo
        {
            Name = "filemanagerstrings-en",
            EmbeddedResourcePath = prefix + "strings.en.json",
        };
        yield return new PluginPageInfo
        {
            Name = "filemanagerstrings-it",
            EmbeddedResourcePath = prefix + "strings.it.json",
        };
    }
}
