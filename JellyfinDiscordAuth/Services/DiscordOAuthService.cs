using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Discord.WebSocket;
using Jellyfin.Database.Implementations.Entities;
using JellyfinDiscordAuth.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model;
using MediaBrowser.Model.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace JellyfinDiscordAuth.Services;

/// <summary>
/// Handles the Discord OAuth2 login flow: authorize URL generation, callback
/// validation, user match/creation, role synchronization, and session issuance.
/// </summary>
public class DiscordOAuthService
{
    private readonly IUserManager _userManager;
    private readonly ISessionManager _sessionManager;
    private readonly ICryptoProvider _cryptoProvider;
    private readonly IProviderManager _providerManager;
    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly DiscordBotService _discordBotService;
    private readonly DiscordUserSyncService _syncService;
    private readonly DiscordAuthSessionService _sessionService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DiscordOAuthService> _logger;

    public DiscordOAuthService(
        IUserManager userManager,
        ISessionManager sessionManager,
        ICryptoProvider cryptoProvider,
        IProviderManager providerManager,
        IServerConfigurationManager serverConfigurationManager,
        DiscordBotService discordBotService,
        DiscordUserSyncService syncService,
        DiscordAuthSessionService sessionService,
        IHttpClientFactory httpClientFactory,
        ILogger<DiscordOAuthService> logger)
    {
        _userManager = userManager;
        _sessionManager = sessionManager;
        _cryptoProvider = cryptoProvider;
        _providerManager = providerManager;
        _serverConfigurationManager = serverConfigurationManager;
        _discordBotService = discordBotService;
        _syncService = syncService;
        _sessionService = sessionService;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private PluginConfiguration Config =>
        DiscordAuthPlugin.Instance?.Configuration
        ?? throw new InvalidOperationException("Plugin configuration is not available.");

    /// <summary>
    /// Builds the Discord authorize URL and stores a CSRF state cookie.
    /// </summary>
    public string BuildAuthorizeUrl(HttpContext httpContext)
    {
        var request = httpContext.Request;
        var redirectUri = $"{GetBaseUrl(request)}/DiscordAuth/Callback";
        var state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        httpContext.Response.Cookies.Append("discord_auth_state", state, new CookieOptions
        {
            HttpOnly = true,
            Secure = request.IsHttps || GetBaseUrl(request).StartsWith("https", StringComparison.OrdinalIgnoreCase),
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromMinutes(10),
        });

        return "https://discord.com/oauth2/authorize?response_type=code"
            + $"&client_id={Config.ClientId}"
            + "&scope=identify%20email"
            + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}"
            + $"&prompt=consent&state={Uri.EscapeDataString(state)}";
    }

    /// <summary>
    /// Validates the OAuth state, exchanges the code, verifies server membership
    /// and roles, matches or creates the Jellyfin user, synchronizes their
    /// permissions, and returns a temporary exchange code.
    /// </summary>
    public async Task<(bool Success, string Result, bool IsError)> ProcessCallbackAsync(HttpContext httpContext, string code, string? state)
    {
        if (!httpContext.Request.Cookies.TryGetValue("discord_auth_state", out var expectedState)
            || string.IsNullOrEmpty(expectedState)
            || !string.Equals(expectedState, state, StringComparison.Ordinal))
        {
            _logger.LogWarning("Invalid or missing OAuth state parameter. Possible CSRF attempt.");
            return (false, "Invalid or expired session. Please try logging in again.", true);
        }

        httpContext.Response.Cookies.Delete("discord_auth_state");

        var request = httpContext.Request;
        var redirectUri = $"{GetBaseUrl(request)}/DiscordAuth/Callback";
        using var httpClient = _httpClientFactory.CreateClient();

        var tokenResponse = await httpClient.PostAsync(
            "https://discord.com/api/oauth2/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                { "client_id", Config.ClientId },
                { "client_secret", Config.ClientSecret },
                { "grant_type", "authorization_code" },
                { "code", code },
                { "redirect_uri", redirectUri },
            })).ConfigureAwait(false);

        var tokenJson = await tokenResponse.Content.ReadAsStringAsync().ConfigureAwait(false);
        var tokenData = JsonConvert.DeserializeObject<Dictionary<string, object>>(tokenJson);
        string? accessToken = tokenData?.TryGetValue("access_token", out var tokenValue) == true
            ? tokenValue?.ToString()
            : null;

        if (string.IsNullOrEmpty(accessToken))
        {
            _logger.LogError("Failed to exchange Discord authorization code for access token.");
            return (false, "Failed to authenticate with Discord.", true);
        }

        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var userResponse = await httpClient.GetAsync("https://discord.com/api/users/@me").ConfigureAwait(false);
        var userJson = await userResponse.Content.ReadAsStringAsync().ConfigureAwait(false);
        var userData = JsonConvert.DeserializeObject<DiscordUser>(userJson);
        if (userData == null || string.IsNullOrEmpty(userData.Id))
        {
            _logger.LogError("Failed to deserialize Discord user data.");
            return (false, "Failed to retrieve Discord user information.", true);
        }

        var username = userData.Global_name ?? userData.Username;
        _logger.LogInformation("Discord user data received for {Username}.", username);

        // Verify server membership and collect the user's roles. REST is used
        // first so login sync works even when the gateway bot is disconnected;
        // the socket client is consulted as a fallback.
        List<DiscordRoleInfo>? discordRoles = null;
        if (!string.IsNullOrWhiteSpace(Config.ServerId?.Trim()))
        {
            discordRoles = await FetchMemberRolesAsync(httpClient, Config.ServerId.Trim(), userData.Id).ConfigureAwait(false);
            if (discordRoles == null)
            {
                discordRoles = await FetchMemberRolesFromSocketAsync(Config.ServerId.Trim(), userData.Id).ConfigureAwait(false);
            }

            if (discordRoles == null)
            {
                return (false, "You must be a member of the server to access Jellyfin.", true);
            }

            if (discordRoles.Count == 0)
            {
                return (false, "You must have a role other than @everyone to access Jellyfin.", true);
            }
        }
        else
        {
            // Fail closed: without a configured server there is no
            // membership or role check, so anyone with a Discord account
            // could sign up with creation-default (all-library) permissions.
            _logger.LogWarning("Server ID is not set in the plugin configuration; denying Discord login.");
            return (false, "Discord authentication is not fully configured. Please contact an administrator.", true);
        }

        // Match or create the Jellyfin user, then persist the link BEFORE
        // synchronizing so a later failure can never strand a half-linked user.
        var user = await ResolveOrCreateUserAsync(username, userData).ConfigureAwait(false);
        if (user == null)
        {
            return (false, "Something went wrong", true);
        }

        Config.DiscordUserData[user.Id] = userData;
        DiscordAuthPlugin.Instance?.SaveConfiguration();

        // Synchronize permissions from the roles collected above, using the
        // resolved user object directly. Fail closed: if the sync does not
        // persist, do not issue a session with stale or default permissions.
        // The link stays saved so the next login retries the sync.
        if (discordRoles != null)
        {
            var synced = await _syncService.ApplyDiscordRolesAsync(user, discordRoles).ConfigureAwait(false);
            if (!synced)
            {
                return (false, "Failed to synchronize your permissions. Please try logging in again.", true);
            }
        }

        try
        {
            await SaveDiscordAvatarAsync(httpClient, user, userData).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save Discord avatar.");
        }

        var authRequest = new AuthenticationRequest
        {
            UserId = user.Id,
            Username = user.Username,
            App = "Discord",
            AppVersion = "1.0.0.0",
            DeviceId = Guid.NewGuid().ToString("N"),
            DeviceName = "Discord OAuth2",
        };

        var authenticationResult = await _sessionManager.AuthenticateDirect(authRequest).ConfigureAwait(false);
        _logger.LogInformation("Discord auth successful for user {Username}.", username);

        var exchangeCode = _sessionService.CreateSession(
            authenticationResult.AccessToken,
            authenticationResult.User.Id,
            authenticationResult.User.ServerId,
            authenticationResult.User.Name);

        return (true, exchangeCode, false);
    }

    /// <summary>Exchanges a temporary code for the real Jellyfin authentication data.</summary>
    public DiscordAuthSession? ExchangeCode(string code) => _sessionService.RetrieveAndRemoveSession(code);

    internal async Task<User?> ResolveOrCreateUserAsync(string displayName, DiscordUser userData)
    {
        try
        {
            // 1. Preferred: existing Discord -> Jellyfin link (validated).
            var linked = _syncService.ResolveUserByDiscordId(userData.Id);
            if (linked != null)
            {
                if (!string.Equals(linked.Username, displayName, StringComparison.Ordinal))
                {
                    linked.Username = displayName;
                    await _userManager.UpdateUserAsync(linked).ConfigureAwait(false);
                }

                return linked;
            }

            // 2. No link: create a fresh account. There is deliberately no
            // name-based fallback here: display names are attacker-controlled,
            // so matching by name would let anyone adopt an existing
            // Jellyfin account (including an admin's) by choosing its name.
            // Existing manual accounts are attached via the admin linking
            // tool instead.
            _logger.LogInformation("SSO user {Username} does not exist, creating...", displayName);
            var created = await _userManager.CreateUserAsync(displayName).ConfigureAwait(false);
            created.AuthenticationProviderId = typeof(DiscordAuthenticationProvider).FullName!;
            created.Password = _cryptoProvider.CreatePasswordHash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))).ToString();
            await _userManager.UpdateUserAsync(created).ConfigureAwait(false);
            return created;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolving or creating user {Username}.", displayName);
            return null;
        }
    }

    /// <summary>
    /// Looks up a Discord user in the configured server via the bot token and
    /// returns their identity, or null if they are not a member (or the
    /// lookup failed). Used by the admin linking tool.
    /// </summary>
    public async Task<DiscordUser?> GetGuildMemberAsync(string discordUserId)
    {
        try
        {
            var serverId = Config.ServerId?.Trim() ?? string.Empty;
            if (!ulong.TryParse(serverId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedServerId)
                || !ulong.TryParse(discordUserId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedUserId))
            {
                return null;
            }

            var botClient = _httpClientFactory.CreateClient();
            botClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bot", Config.BotToken?.Trim() ?? string.Empty);

            var response = await botClient.GetAsync($"https://discord.com/api/v10/guilds/{parsedServerId}/members/{parsedUserId}").ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Admin member lookup for {DiscordId} returned {Status}.", discordUserId, response.StatusCode);
                return null;
            }

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("user", out var userElement))
            {
                return null;
            }

            return JsonConvert.DeserializeObject<DiscordUser>(userElement.GetRawText());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Guild member lookup failed for {DiscordId}.", discordUserId);
            return null;
        }
    }

    /// <summary>Fetches a guild member's roles via the Discord REST API, creating the HTTP client internally.</summary>
    public Task<List<DiscordRoleInfo>?> FetchMemberRolesForUserAsync(string serverId, string discordUserId) =>
        FetchMemberRolesAsync(_httpClientFactory.CreateClient(), serverId, discordUserId);

    /// <summary>Fetches a guild member's roles via the Discord REST API (bot token).</summary>
    public async Task<List<DiscordRoleInfo>?> FetchMemberRolesAsync(HttpClient httpClient, string serverId, string discordUserId)
    {
        try
        {
            if (!ulong.TryParse(serverId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedServerId)
                || !ulong.TryParse(discordUserId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedUserId))
            {
                return null;
            }

            // Bot token authenticates the guild member lookup; the user's own
            // access token cannot read guild members.
            var botClient = _httpClientFactory.CreateClient();
            botClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bot", Config.BotToken?.Trim() ?? string.Empty);

            var response = await botClient.GetAsync($"https://discord.com/api/v10/guilds/{parsedServerId}/members/{parsedUserId}").ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Discord member lookup for {DiscordId} returned {Status}.", discordUserId, response.StatusCode);
                return null;
            }

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("roles", out var rolesElement) || rolesElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            // Role IDs only; resolve names from the guild role list for the
            // name-based fallback path.
            var roleIds = rolesElement.EnumerateArray()
                .Select(e => e.GetString())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .ToList();
            return await ResolveRoleNamesAsync(botClient, parsedServerId, roleIds).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Discord REST member lookup failed for {DiscordId}.", discordUserId);
            return null;
        }
    }

    private async Task<List<DiscordRoleInfo>?> ResolveRoleNamesAsync(HttpClient botClient, ulong serverId, List<string> roleIds)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var response = await botClient.GetAsync($"https://discord.com/api/v10/guilds/{serverId}/roles").ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                foreach (var role in doc.RootElement.EnumerateArray())
                {
                    if (role.TryGetProperty("id", out var idEl) && role.TryGetProperty("name", out var nameEl))
                    {
                        names[idEl.GetString() ?? string.Empty] = nameEl.GetString() ?? string.Empty;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Discord role list lookup failed; names unavailable.");
        }

        var everyoneId = names.FirstOrDefault(kvp => string.Equals(kvp.Value, "@everyone", StringComparison.Ordinal)).Key;
        return roleIds
            .Where(id => !string.Equals(id, everyoneId, StringComparison.Ordinal))
            .Select(id => new DiscordRoleInfo(id, names.TryGetValue(id, out var n) ? n : string.Empty))
            .ToList();
    }

    private Task<List<DiscordRoleInfo>?> FetchMemberRolesFromSocketAsync(string serverId, string discordUserId)
    {
        if (!ulong.TryParse(serverId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedServerId)
            || !ulong.TryParse(discordUserId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedUserId))
        {
            return Task.FromResult<List<DiscordRoleInfo>?>(null);
        }

        var guild = _discordBotService.Client?.GetGuild(parsedServerId);
        var member = guild?.Users.FirstOrDefault(u => u.Id == parsedUserId);
        if (member == null)
        {
            return Task.FromResult<List<DiscordRoleInfo>?>(null);
        }

        return Task.FromResult<List<DiscordRoleInfo>?>(member.Roles
            .Where(r => !r.IsEveryone)
            .Select(r => new DiscordRoleInfo(r.Id.ToString(CultureInfo.InvariantCulture), r.Name))
            .ToList());
    }

    private string GetBaseUrl(HttpRequest request)
    {
        var serverUrl = Config.ServerUrl?.Trim().TrimEnd('/');
        return string.IsNullOrEmpty(serverUrl) ? $"{request.Scheme}://{request.Host}" : serverUrl;
    }

    private async Task SaveDiscordAvatarAsync(HttpClient httpClient, User user, DiscordUser userData)
    {
        var avatarUrl = $"https://cdn.discordapp.com/avatars/{userData.Id}/{userData.Avatar}.png";
        var avatarResponse = await httpClient.GetAsync(avatarUrl).ConfigureAwait(false);

        if (!avatarResponse.Content.Headers.TryGetValues("Content-Type", out var contentTypeList))
        {
            throw new InvalidOperationException($"Cannot get Content-Type of image: {avatarUrl}");
        }

        var contentType = contentTypeList.First();
        if (!contentType.StartsWith("image", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Content type of avatar URL is not an image, got: {contentType}");
        }

        var extension = contentType.Split('/').Last();
        var stream = await avatarResponse.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await using (stream)
        {
            var userDataPath = Path.Combine(_serverConfigurationManager.ApplicationPaths.UserConfigurationDirectoryPath, user.Username);
            if (user.ProfileImage is not null)
            {
                await _userManager.ClearProfileImageAsync(user).ConfigureAwait(false);
            }

            user.ProfileImage = new ImageInfo(Path.Combine(userDataPath, "profile" + extension));
            await _providerManager.SaveImage(stream, contentType, user.ProfileImage.Path).ConfigureAwait(false);
            await _userManager.UpdateUserAsync(user).ConfigureAwait(false);
        }
    }
}
