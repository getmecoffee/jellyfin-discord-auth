using System;
using System.Collections.Generic;
using JellyfinDiscordAuth.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth;

/// <summary>
/// Discord OAuth authentication plugin for Jellyfin.
///
/// Users sign in with Discord; Jellyfin library access is synchronized from
/// Discord server roles. The plugin GUID and configuration schema intentionally
/// match the predecessor plugin so an existing installation upgrades in place
/// and keeps its configuration.
/// </summary>
public class DiscordAuthPlugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    private readonly ILogger<DiscordAuthPlugin> _logger;

    public DiscordAuthPlugin(
        IApplicationPaths applicationPaths,
        IXmlSerializer xmlSerializer,
        ILogger<DiscordAuthPlugin> logger)
        : base(applicationPaths, xmlSerializer)
    {
        _logger = logger;
        Instance = this;
        _logger.LogInformation("Discord Authentication plugin initialized.");
    }

    /// <inheritdoc />
    public override string Name => "Discord Authentication";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("359a7d2a-1c54-4e70-abbb-01bc73f098cf");

    /// <summary>Gets the current plugin instance.</summary>
    public static DiscordAuthPlugin? Instance { get; private set; }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = Name,
                EnableInMainMenu = true,
                MenuIcon = "settings",
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
            },
            new PluginPageInfo
            {
                Name = "Discord Authentication - Account Linking",
                DisplayName = "Discord Account Linking",
                EnableInMainMenu = true,
                MenuIcon = "link",
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.linkingPage.html",
            },
        ];
    }
}
