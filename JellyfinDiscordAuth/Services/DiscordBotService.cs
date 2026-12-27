using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Discord;
using Discord.WebSocket;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth.Services;

/// <summary>Hosted service managing the Discord bot (gateway) lifecycle.</summary>
public class DiscordBotService : IHostedService, IAsyncDisposable, IDisposable
{
    private readonly ILogger<DiscordBotService> _logger;
    private readonly DiscordUserSyncService _syncService;

    public DiscordBotService(ILogger<DiscordBotService> logger, DiscordUserSyncService syncService)
    {
        _logger = logger;
        _syncService = syncService;

        if (DiscordAuthPlugin.Instance != null)
        {
            DiscordAuthPlugin.Instance.ConfigurationChanged += OnConfigurationChanged;
        }
    }

    /// <summary>Gets the Discord socket client, or null while disconnected.</summary>
    public DiscordSocketClient? Client { get; private set; }

    internal static bool IsConfiguredGuild(string? configuredServerId, ulong guildId) =>
        ulong.TryParse(configuredServerId?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var configuredGuildId)
        && configuredGuildId == guildId;

    private bool IsConfiguredGuild(ulong guildId) =>
        IsConfiguredGuild(DiscordAuthPlugin.Instance?.Configuration.ServerId, guildId);

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => StartDiscordBotAsync();

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => StopDiscordBotAsync();

    private async void OnConfigurationChanged(object? sender, BasePluginConfiguration e)
    {
        _logger.LogInformation("Configuration changed. Restarting Discord bot.");
        await StopDiscordBotAsync().ConfigureAwait(false);
        await StartDiscordBotAsync().ConfigureAwait(false);
    }

    private async Task StartDiscordBotAsync()
    {
        var config = DiscordAuthPlugin.Instance?.Configuration;
        if (config == null)
        {
            _logger.LogWarning("Plugin configuration is not available; skipping Discord bot start.");
            return;
        }

        if (string.IsNullOrWhiteSpace(config.BotToken))
        {
            _logger.LogWarning("Bot token is not configured; skipping Discord bot start.");
            return;
        }

        try
        {
            await StopDiscordBotAsync().ConfigureAwait(false);

            var socketConfig = new DiscordSocketConfig
            {
                GatewayIntents = GatewayIntents.AllUnprivileged | GatewayIntents.Guilds | GatewayIntents.GuildMembers,
            };

            Client = new DiscordSocketClient(socketConfig);
            Client.Log += OnDiscordLog;

            await Client.LoginAsync(TokenType.Bot, config.BotToken).ConfigureAwait(false);
            await Client.StartAsync().ConfigureAwait(false);

            Client.Ready += OnReady;
            Client.LoggedOut += OnLoggedOut;
            Client.Disconnected += OnDisconnected;
            Client.JoinedGuild += OnJoinedGuild;
            Client.UserJoined += OnUserJoined;
            Client.UserLeft += OnUserLeft;
            Client.GuildMemberUpdated += OnGuildMemberUpdated;

            _logger.LogInformation("Discord socket client started.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start the Discord bot.");
        }
    }

    private async Task StopDiscordBotAsync()
    {
        if (Client == null)
        {
            return;
        }

        try
        {
            Client.Ready -= OnReady;
            Client.LoggedOut -= OnLoggedOut;
            Client.Disconnected -= OnDisconnected;
            Client.JoinedGuild -= OnJoinedGuild;
            Client.UserJoined -= OnUserJoined;
            Client.UserLeft -= OnUserLeft;
            Client.GuildMemberUpdated -= OnGuildMemberUpdated;

            await Client.LogoutAsync().ConfigureAwait(false);
            await Client.StopAsync().ConfigureAwait(false);
            Client.Dispose();
            Client = null;
            _logger.LogInformation("Discord socket client stopped.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop the Discord bot.");
        }
    }

    private Task OnReady()
    {
        _logger.LogInformation("Connected. Listing guilds...");
        if (Client != null)
        {
            foreach (var guild in Client.Guilds)
            {
                _logger.LogInformation("Guild: {GuildName} ({GuildId})", guild.Name, guild.Id);
            }
        }

        return Task.CompletedTask;
    }

    private Task OnLoggedOut()
    {
        _logger.LogInformation("Logged out.");
        return Task.CompletedTask;
    }

    private Task OnDisconnected(Exception exception)
    {
        _logger.LogInformation("Disconnected: {Message}", exception.Message);
        return Task.CompletedTask;
    }

    private Task OnJoinedGuild(SocketGuild guild)
    {
        _logger.LogInformation("Joined guild: {GuildName} ({GuildId})", guild.Name, guild.Id);
        return Task.CompletedTask;
    }

    private Task OnUserJoined(SocketGuildUser user) =>
        IsConfiguredGuild(user.Guild.Id) ? _syncService.HandleUserJoinedAsync(user) : Task.CompletedTask;

    private Task OnUserLeft(SocketGuild guild, SocketUser user) =>
        IsConfiguredGuild(guild.Id) ? _syncService.HandleUserLeftAsync(user) : Task.CompletedTask;

    private async Task OnGuildMemberUpdated(Cacheable<SocketGuildUser, ulong> cacheable, SocketGuildUser user)
    {
        if (!IsConfiguredGuild(user.Guild.Id))
        {
            return;
        }

        var jellyfinUser = _syncService.ResolveUserByDiscordId(user.Id.ToString(CultureInfo.InvariantCulture));
        if (jellyfinUser == null)
        {
            return;
        }

        var synced = await _syncService.ApplyDiscordRolesAsync(
            jellyfinUser,
            DiscordRoleInfo.FromSocketGuildUser(user)).ConfigureAwait(false);
        if (!synced)
        {
            _logger.LogError("Role sync failed for {Username} on member update; existing permissions kept.", user.Username);
        }
    }

    private Task OnDiscordLog(LogMessage message)
    {
        switch (message.Severity)
        {
            case LogSeverity.Critical:
            case LogSeverity.Error:
                _logger.LogError(message.Exception, "[{Severity}] {Source}: {Message}", message.Severity, message.Source, message.Message);
                break;
            case LogSeverity.Warning:
                _logger.LogWarning("[{Severity}] {Source}: {Message}", message.Severity, message.Source, message.Message);
                break;
            case LogSeverity.Info:
                _logger.LogInformation("[{Severity}] {Source}: {Message}", message.Severity, message.Source, message.Message);
                break;
            default:
                _logger.LogDebug("[{Severity}] {Source}: {Message}", message.Severity, message.Source, message.Message);
                break;
        }

        return Task.CompletedTask;
    }

    private void UnsubscribeFromConfiguration()
    {
        if (DiscordAuthPlugin.Instance != null)
        {
            DiscordAuthPlugin.Instance.ConfigurationChanged -= OnConfigurationChanged;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        UnsubscribeFromConfiguration();

        if (Client != null)
        {
            var client = Client;
            Client = null;
            _ = Task.Run(async () =>
            {
                try
                {
                    await client.LogoutAsync().ConfigureAwait(false);
                    await client.StopAsync().ConfigureAwait(false);
                    client.Dispose();
                }
                catch
                {
                    // Best-effort cleanup.
                }
            });
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        UnsubscribeFromConfiguration();
        await StopDiscordBotAsync().ConfigureAwait(false);
    }
}
