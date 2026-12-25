using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth.Services;

/// <summary>
/// Issues and redeems temporary exchange codes so the Jellyfin access token
/// never travels in a redirect URL. Codes are single-use and expire in 5 minutes.
/// </summary>
public class DiscordAuthSessionService : IHostedService
{
    private readonly ILogger<DiscordAuthSessionService> _logger;
    private readonly ConcurrentDictionary<string, DiscordAuthSession> _sessions = new();
    private Timer? _cleanupTimer;

    public DiscordAuthSessionService(ILogger<DiscordAuthSessionService> logger)
    {
        _logger = logger;
    }

    /// <summary>Creates a temporary session and returns its exchange code.</summary>
    public string CreateSession(string accessToken, Guid userId, string serverId, string username)
    {
        var code = Guid.NewGuid().ToString("N");
        _sessions.TryAdd(code, new DiscordAuthSession
        {
            Code = code,
            AccessToken = accessToken,
            UserId = userId,
            ServerId = serverId,
            Username = username,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
        });

        _logger.LogInformation("Created Discord auth session for user {Username} ({UserId}).", username, userId);
        return code;
    }

    /// <summary>Retrieves and removes a session by exchange code; null if unknown or expired.</summary>
    public DiscordAuthSession? RetrieveAndRemoveSession(string code)
    {
        if (!_sessions.TryRemove(code, out var session))
        {
            return null;
        }

        if (session.ExpiresAt < DateTimeOffset.UtcNow)
        {
            _logger.LogWarning("Discord auth session {Code} has expired.", code);
            return null;
        }

        return session;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cleanupTimer = new Timer(
            _ => CleanupExpiredSessions(),
            null,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _cleanupTimer?.Dispose();
        _sessions.Clear();
        return Task.CompletedTask;
    }

    private void CleanupExpiredSessions()
    {
        var now = DateTimeOffset.UtcNow;
        var expiredKeys = _sessions
            .Where(kvp => kvp.Value.ExpiresAt < now)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in expiredKeys)
        {
            _sessions.TryRemove(key, out _);
        }

        if (expiredKeys.Count > 0)
        {
            _logger.LogInformation("Cleaned up {Count} expired Discord auth sessions.", expiredKeys.Count);
        }
    }
}
