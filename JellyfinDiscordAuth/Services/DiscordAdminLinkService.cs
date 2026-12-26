using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using JellyfinDiscordAuth.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth.Services;

/// <summary>
/// Admin tool for linking existing (manually created) Jellyfin accounts to
/// Discord identities. Linking persists the Discord user link and immediately
/// synchronizes the account's permissions from the Discord user's roles, the
/// same path a fresh OAuth signup takes.
/// </summary>
public class DiscordAdminLinkService
{
    private readonly IUserManager _userManager;
    private readonly DiscordOAuthService _oauthService;
    private readonly DiscordUserSyncService _syncService;
    private readonly ILogger<DiscordAdminLinkService> _logger;

    public DiscordAdminLinkService(
        IUserManager userManager,
        DiscordOAuthService oauthService,
        DiscordUserSyncService syncService,
        ILogger<DiscordAdminLinkService> logger)
    {
        _userManager = userManager;
        _oauthService = oauthService;
        _syncService = syncService;
        _logger = logger;
    }

    /// <summary>One Jellyfin account and its current Discord link, if any.</summary>
    public sealed record UserLinkStatus(
        Guid UserId,
        string Username,
        bool IsAdministrator,
        bool IsDisabled,
        string? LinkedDiscordId,
        string? LinkedDiscordUsername,
        string? LinkedGlobalName);

    /// <summary>Result of a link/unlink attempt.</summary>
    public sealed record LinkResult(bool Success, string Message, UserLinkStatus? User);

    private PluginConfiguration Config =>
        DiscordAuthPlugin.Instance?.Configuration
        ?? throw new InvalidOperationException("Plugin configuration is not available.");

    /// <summary>Lists every Jellyfin user with their current Discord link state.</summary>
    public IReadOnlyList<UserLinkStatus> GetLinkStatus()
    {
        var data = Config.DiscordUserData;
        return _userManager.GetUsers()
            .OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
            .Select(u => data != null && data.TryGetValue(u.Id, out var linked)
                ? new UserLinkStatus(
                    u.Id,
                    u.Username,
                    u.HasPermission(PermissionKind.IsAdministrator),
                    u.HasPermission(PermissionKind.IsDisabled),
                    linked.Id,
                    linked.Username,
                    linked.Global_name)
                : new UserLinkStatus(
                    u.Id,
                    u.Username,
                    u.HasPermission(PermissionKind.IsAdministrator),
                    u.HasPermission(PermissionKind.IsDisabled),
                    null,
                    null,
                    null))
            .ToList();
    }

    /// <summary>
    /// Links an existing Jellyfin account to a Discord user ID, then syncs the
    /// account's permissions from that Discord user's roles.
    /// </summary>
    public async Task<LinkResult> LinkUserAsync(Guid jellyfinUserId, string discordUserId)
    {
        var user = _userManager.GetUserById(jellyfinUserId);
        if (user == null)
        {
            return new LinkResult(false, "Jellyfin user not found.", null);
        }

        var discordId = (discordUserId ?? string.Empty).Trim();
        if (!ulong.TryParse(discordId, out _))
        {
            return new LinkResult(false, "Enter a numeric Discord user ID.", null);
        }

        var data = Config.DiscordUserData;
        if (data != null)
        {
            var existing = data.FirstOrDefault(e => string.Equals(e.Value.Id, discordId, StringComparison.Ordinal));
            if (existing.Key != Guid.Empty && existing.Key != jellyfinUserId)
            {
                return new LinkResult(false, "That Discord account is already linked to another Jellyfin user.", null);
            }
        }

        var member = await _oauthService.GetGuildMemberAsync(discordId).ConfigureAwait(false);
        if (member == null)
        {
            return new LinkResult(false, "Discord user not found in this server (or the bot token is invalid).", null);
        }

        data![jellyfinUserId] = member;
        DiscordAuthPlugin.Instance?.SaveConfiguration();
        _logger.LogInformation("Admin linked Jellyfin user {User} to Discord user {DiscordId}.", user.Username, discordId);

        var roles = await _oauthService.FetchMemberRolesForUserAsync(Config.ServerId?.Trim() ?? string.Empty, discordId).ConfigureAwait(false);
        if (roles != null)
        {
            if (!await _syncService.ApplyDiscordRolesAsync(user, roles).ConfigureAwait(false))
            {
                // The link is saved, but the permission update did not persist.
                // Report it so the admin knows the sync must be retried.
                _logger.LogError("Linked {User} to Discord {DiscordId} but permission sync failed.", user.Username, discordId);
                return new LinkResult(false, "Linked, but permission sync failed; permissions unchanged.", FindStatus(jellyfinUserId));
            }
        }
        else
        {
            _logger.LogWarning("Linked {User} to Discord {DiscordId} but role lookup failed; permissions unchanged.", user.Username, discordId);
        }

        return new LinkResult(true, "Linked and permissions synced.", FindStatus(jellyfinUserId));
    }

    /// <summary>Removes a Discord link. Permissions are left as they are.</summary>
    public LinkResult UnlinkUserAsync(Guid jellyfinUserId)
    {
        var user = _userManager.GetUserById(jellyfinUserId);
        if (user == null)
        {
            return new LinkResult(false, "Jellyfin user not found.", null);
        }

        var data = Config.DiscordUserData;
        if (data == null || !data.Remove(jellyfinUserId))
        {
            return new LinkResult(false, "This account has no Discord link.", null);
        }

        DiscordAuthPlugin.Instance?.SaveConfiguration();
        _logger.LogInformation("Admin unlinked Jellyfin user {User}.", user.Username);
        return new LinkResult(true, "Unlinked. Permissions were left unchanged.", FindStatus(jellyfinUserId));
    }

    private UserLinkStatus? FindStatus(Guid userId) =>
        GetLinkStatus().FirstOrDefault(s => s.UserId == userId);
}
