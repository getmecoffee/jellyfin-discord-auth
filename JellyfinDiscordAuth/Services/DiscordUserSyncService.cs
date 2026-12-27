using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Discord.WebSocket;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using JellyfinDiscordAuth.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth.Services;

/// <summary>A Discord role as seen by the sync service: ID plus display name.</summary>
public readonly record struct DiscordRoleInfo(string Id, string Name)
{
    /// <summary>Projects the roles of a socket guild member, excluding @everyone.</summary>
    public static List<DiscordRoleInfo> FromSocketGuildUser(SocketGuildUser user) =>
        user.Roles
            .Where(r => !r.IsEveryone)
            .Select(r => new DiscordRoleInfo(r.Id.ToString(CultureInfo.InvariantCulture), r.Name))
            .ToList();
}

/// <summary>
/// Synchronizes Discord server roles into Jellyfin user permissions and
/// library access. Callers pass the already-resolved Jellyfin <see cref="User"/>;
/// this service never re-derives the user from a display name, which was the
/// source of silent sync failures in the predecessor implementation.
/// </summary>
public class DiscordUserSyncService
{
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<DiscordUserSyncService> _logger;

    public DiscordUserSyncService(
        IUserManager userManager,
        ILibraryManager libraryManager,
        ILogger<DiscordUserSyncService> logger)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    private PluginConfiguration Configuration =>
        DiscordAuthPlugin.Instance?.Configuration
        ?? throw new InvalidOperationException("Plugin instance is not available.");

    /// <summary>
    /// Applies Discord roles to a Jellyfin user, updating permissions and library access.
    /// </summary>
    /// <param name="user">The Jellyfin user to update.</param>
    /// <param name="discordRoles">The Discord roles the user currently holds, excluding @everyone.</param>
    /// <returns>True when the update persisted; false when it failed, so callers can fail closed.</returns>
    public async Task<bool> ApplyDiscordRolesAsync(User user, IEnumerable<DiscordRoleInfo> discordRoles)
    {
        try
        {
            var roles = discordRoles.ToList();

            if (roles.Count == 0)
            {
                // No roles beyond @everyone: lock the account out.
                user.SetPermission(PermissionKind.IsDisabled, true);
                await _userManager.UpdateUserAsync(user).ConfigureAwait(false);
                _logger.LogInformation("User {Username} ({UserId}) disabled: no Discord roles.", user.Username, user.Id);
                return true;
            }

            var roleIds = roles.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            var adminRoleId = (Configuration.AdminRoleId ?? string.Empty).Trim();
            var isAdmin = !string.IsNullOrWhiteSpace(adminRoleId) && roleIds.Contains(adminRoleId);

            user.SetPermission(PermissionKind.IsAdministrator, isAdmin);
            user.SetPermission(PermissionKind.EnableContentDeletion, isAdmin);
            user.SetPermission(PermissionKind.IsDisabled, false);

            if (isAdmin)
            {
                // Administrators see every library; per-library mappings do not restrict them.
                user.SetPermission(PermissionKind.EnableAllFolders, true);
                user.SetPreference(PreferenceKind.EnabledFolders, []);
            }
            else
            {
                // Always set EnableAllFolders explicitly. Leaving it untouched
                // (the predecessor's behavior when no admin role was configured)
                // silently kept the creation-time default of "all folders".
                user.SetPermission(PermissionKind.EnableAllFolders, false);
                user.SetPreference(PreferenceKind.EnabledFolders, GetLibraryAccess(roles));
            }

            await _userManager.UpdateUserAsync(user).ConfigureAwait(false);
            _logger.LogInformation("User {Username} ({UserId}) updated from Discord roles.", user.Username, user.Id);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply Discord roles to Jellyfin user {UserId}.", user.Id);
            return false;
        }
    }

    /// <summary>
    /// Resolves the Jellyfin user linked to a Discord ID, pruning stale links
    /// whose Jellyfin user no longer exists.
    /// </summary>
    /// <param name="discordUserId">The Discord user ID (decimal string).</param>
    /// <returns>The linked Jellyfin user, or null if none exists.</returns>
    public User? ResolveUserByDiscordId(string discordUserId)
    {
        var data = Configuration.DiscordUserData;
        if (data == null)
        {
            return null;
        }

        var staleKeys = new List<Guid>();
        foreach (var entry in data.Where(e => string.Equals(e.Value.Id, discordUserId, StringComparison.Ordinal)))
        {
            var user = _userManager.GetUserById(entry.Key);
            if (user != null)
            {
                return user;
            }

            // The linked Jellyfin user was deleted; drop the dead link so it
            // can never shadow a valid one again.
            staleKeys.Add(entry.Key);
            _logger.LogWarning("Pruning stale Discord link for Jellyfin user {UserId} (Discord {DiscordId}).", entry.Key, discordUserId);
        }

        foreach (var key in staleKeys)
        {
            data.Remove(key);
        }

        if (staleKeys.Count > 0)
        {
            DiscordAuthPlugin.Instance?.SaveConfiguration();
        }

        return null;
    }

    /// <summary>Handles a user joining the Discord server: assigns default roles and re-syncs a returning user.</summary>
    public async Task HandleUserJoinedAsync(SocketGuildUser user)
    {
        try
        {
            _logger.LogInformation("{Username} ({UserId}) joined the server.", user.Username, user.Id);

            var defaultRoleIds = Configuration.LibraryRoleMappings
                .Where(m => m.UseDefaultAssign && !string.IsNullOrWhiteSpace(m.RoleId))
                .Select(m => m.RoleId.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            foreach (var roleIdText in defaultRoleIds)
            {
                try
                {
                    if (!ulong.TryParse(roleIdText, NumberStyles.None, CultureInfo.InvariantCulture, out var roleId))
                    {
                        continue;
                    }

                    if (user.Guild.Roles.Any(r => r.Id == roleId))
                    {
                        await user.AddRoleAsync(roleId).ConfigureAwait(false);
                    }
                    else
                    {
                        _logger.LogWarning("Default role {RoleId} not found in server {ServerId}.", roleId, user.Guild.Id);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to assign default role {RoleId} to {Username}.", roleIdText, user.Username);
                }
            }

            // A returning user gets their permissions re-synced from their current roles.
            var jellyfinUser = ResolveUserByDiscordId(user.Id.ToString(CultureInfo.InvariantCulture));
            if (jellyfinUser != null)
            {
                var roles = DiscordRoleInfo.FromSocketGuildUser(user);
                if (!await ApplyDiscordRolesAsync(jellyfinUser, roles).ConfigureAwait(false))
                {
                    _logger.LogError("Role sync failed for returning user {Username}; existing permissions kept.", user.Username);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process user join for {Username}.", user.Username);
        }
    }

    /// <summary>Handles a user leaving the Discord server: disables their Jellyfin account.</summary>
    public async Task HandleUserLeftAsync(SocketUser user)
    {
        try
        {
            _logger.LogInformation("{Username} ({UserId}) left the server. Disabling Jellyfin user.", user.Username, user.Id);

            var jellyfinUser = ResolveUserByDiscordId(user.Id.ToString(CultureInfo.InvariantCulture));
            if (jellyfinUser != null)
            {
                jellyfinUser.SetPermission(PermissionKind.IsDisabled, true);
                await _userManager.UpdateUserAsync(jellyfinUser).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to disable Jellyfin user for departing {Username}.", user.Username);
        }
    }

    /// <summary>
    /// Computes the library IDs a user may access from their Discord roles.
    /// With explicit mappings, a library is granted when the user holds the
    /// mapped role. Without mappings, Discord role names are matched against
    /// library names.
    /// </summary>
    public string[] GetLibraryAccess(IEnumerable<DiscordRoleInfo> discordRoles)
    {
        var roles = discordRoles.ToList();
        var libraries = _libraryManager.GetVirtualFolders();
        var mappings = Configuration.LibraryRoleMappings;
        var access = new List<string>();

        if (mappings != null && mappings.Count > 0)
        {
            var roleIds = roles.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var mapping in mappings)
            {
                if (string.IsNullOrWhiteSpace(mapping.LibraryId) || string.IsNullOrWhiteSpace(mapping.RoleId))
                {
                    continue;
                }

                var libraryId = mapping.LibraryId.Trim();
                if (roleIds.Contains(mapping.RoleId.Trim()) && libraries.Any(l => l.ItemId == libraryId))
                {
                    access.Add(libraryId);
                }
            }

            return access.Distinct(StringComparer.Ordinal).ToArray();
        }

        foreach (var library in libraries)
        {
            if (roles.Any(r => string.Equals(r.Name, library.Name, StringComparison.OrdinalIgnoreCase)))
            {
                access.Add(library.ItemId);
            }
        }

        return access.ToArray();
    }
}
