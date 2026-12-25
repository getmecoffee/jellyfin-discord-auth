namespace JellyfinDiscordAuth.Configuration;

/// <summary>Snapshot of a Discord user's identity, stored alongside the Jellyfin user link.</summary>
public class DiscordUser
{
    /// <summary>Gets or sets the Discord user ID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the Discord username (without discriminator).</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Gets or sets the Discord display name (global name), if any.</summary>
    /// <remarks>Property name is kept as <c>Global_name</c> to match the serialized form used by prior versions.</remarks>
    public string? Global_name { get; set; }

    /// <summary>Gets or sets the Discord discriminator (legacy, usually 0).</summary>
    public long Discriminator { get; set; }

    /// <summary>Gets or sets the Discord avatar hash.</summary>
    public string Avatar { get; set; } = string.Empty;

    /// <summary>Gets or sets the Discord email address.</summary>
    public string Email { get; set; } = string.Empty;
}
