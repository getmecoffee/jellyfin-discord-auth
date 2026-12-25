using System;

namespace JellyfinDiscordAuth.Services;

/// <summary>A short-lived, single-use exchange code binding a Discord login to a Jellyfin session.</summary>
public class DiscordAuthSession
{
    /// <summary>Gets or sets the exchange code presented to the completion page.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Gets or sets the Jellyfin access token to hand out on exchange.</summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>Gets or sets the Jellyfin user ID.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the Jellyfin server ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the Jellyfin username.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Gets or sets when the exchange code expires.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}
