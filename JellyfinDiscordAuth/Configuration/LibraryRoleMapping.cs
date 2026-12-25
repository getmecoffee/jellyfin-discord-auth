using System.Collections.Generic;
using System.Xml.Serialization;

namespace JellyfinDiscordAuth.Configuration;

/// <summary>Maps a single Jellyfin library to the Discord role that grants access to it.</summary>
public class LibraryRoleMapping
{
    /// <summary>Gets or sets the Jellyfin library ID (undashed hex, as returned by GetVirtualFolders).</summary>
    public string LibraryId { get; set; } = string.Empty;

    /// <summary>Gets or sets the Discord role ID that grants access to the library.</summary>
    public string RoleId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether this role should be automatically
    /// assigned to users when they join the Discord server.
    /// </summary>
    public bool UseDefaultAssign { get; set; }
}
