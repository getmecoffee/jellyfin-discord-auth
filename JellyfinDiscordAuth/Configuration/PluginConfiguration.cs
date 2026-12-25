using System;
using System.Collections.Generic;
using System.Xml.Serialization;
using MediaBrowser.Model.Plugins;

namespace JellyfinDiscordAuth.Configuration;

/// <summary>Plugin configuration, persisted as JellyfinDiscordAuth.xml.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    public PluginConfiguration()
    {
        ServerUrl = string.Empty;
        ClientId = string.Empty;
        ClientSecret = string.Empty;
        BotToken = string.Empty;
        ServerId = string.Empty;
        DefaultRoles = string.Empty;
        AdminRoleId = string.Empty;
        LibraryRoleMappings = new List<LibraryRoleMapping>();
        DiscordUserData = new SerializableDictionary<Guid, DiscordUser>();
    }

    /// <summary>Gets or sets the public Jellyfin URL, used for the OAuth redirect URI.</summary>
    public string ServerUrl { get; set; }

    /// <summary>Gets or sets the Discord OAuth client ID.</summary>
    public string ClientId { get; set; }

    /// <summary>Gets or sets the Discord OAuth client secret.</summary>
    public string ClientSecret { get; set; }

    /// <summary>Gets or sets the Discord bot token.</summary>
    public string BotToken { get; set; }

    /// <summary>Gets or sets the Discord server (guild) ID that users must belong to.</summary>
    public string ServerId { get; set; }

    /// <summary>Gets or sets legacy default-role setting (unused, retained for config compatibility).</summary>
    public string DefaultRoles { get; set; }

    /// <summary>Gets or sets the Discord role ID that grants Jellyfin administrator rights.</summary>
    public string AdminRoleId { get; set; }

    /// <summary>Gets or sets the per-library Discord role mappings.</summary>
    public List<LibraryRoleMapping> LibraryRoleMappings { get; set; }

    /// <summary>Gets or sets the link between Jellyfin user IDs and Discord user data.</summary>
    [XmlElement("DiscordUserData")]
    public SerializableDictionary<Guid, DiscordUser> DiscordUserData { get; set; }
}
