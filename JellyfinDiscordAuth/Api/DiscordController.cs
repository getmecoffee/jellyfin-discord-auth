using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mime;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using JellyfinDiscordAuth.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth.Api;

/// <summary>API controller for the Discord OAuth2 login flow, configuration data, and admin account linking.</summary>
[ApiController]
[Route("DiscordAuth")]
public class DiscordController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly DiscordBotService _discordBotService;
    private readonly DiscordOAuthService _oauthService;
    private readonly DiscordAdminLinkService _adminLinkService;
    private readonly IAuthorizationContext _authorizationContext;
    private readonly ILogger<DiscordController> _logger;

    public DiscordController(
        ILibraryManager libraryManager,
        DiscordBotService discordBotService,
        DiscordOAuthService oauthService,
        DiscordAdminLinkService adminLinkService,
        IAuthorizationContext authorizationContext,
        ILogger<DiscordController> logger)
    {
        _libraryManager = libraryManager;
        _discordBotService = discordBotService;
        _oauthService = oauthService;
        _adminLinkService = adminLinkService;
        _authorizationContext = authorizationContext;
        _logger = logger;
    }

    /// <summary>
    /// Verifies the caller is an authenticated Jellyfin administrator.
    /// Returns null and writes a 401/403 response when the check fails.
    /// </summary>
    private async Task<AuthorizationInfo?> RequireAdminAsync()
    {
        var info = await _authorizationContext.GetAuthorizationInfo(HttpContext).ConfigureAwait(false);
        if (info?.IsAuthenticated != true || info.User == null)
        {
            return null;
        }

        if (!info.User.HasPermission(PermissionKind.IsAdministrator))
        {
            _logger.LogWarning("Non-admin user {UserId} attempted to use the Discord admin tools.", info.UserId);
            return null;
        }

        return info;
    }

    /// <summary>Lists every Jellyfin user and their Discord link state. Admin-only.</summary>
    [HttpGet("Admin/LinkStatus")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<IActionResult> GetAdminLinkStatus()
    {
        if (await RequireAdminAsync().ConfigureAwait(false) == null)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Administrator access required." });
        }

        return Ok(_adminLinkService.GetLinkStatus());
    }

    /// <summary>Links an existing Jellyfin account to a Discord user ID and syncs their permissions. Admin-only.</summary>
    [HttpPost("Admin/Link")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<IActionResult> LinkUser([FromBody] LinkUserRequest request)
    {
        if (await RequireAdminAsync().ConfigureAwait(false) == null)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Administrator access required." });
        }

        if (request == null || request.JellyfinUserId == Guid.Empty || string.IsNullOrWhiteSpace(request.DiscordUserId))
        {
            return BadRequest(new { message = "JellyfinUserId and DiscordUserId are required." });
        }

        var result = await _adminLinkService.LinkUserAsync(request.JellyfinUserId, request.DiscordUserId).ConfigureAwait(false);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>Removes a Discord link from a Jellyfin account. Admin-only.</summary>
    [HttpPost("Admin/Unlink")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<IActionResult> UnlinkUser([FromBody] UnlinkUserRequest request)
    {
        if (await RequireAdminAsync().ConfigureAwait(false) == null)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Administrator access required." });
        }

        if (request == null || request.JellyfinUserId == Guid.Empty)
        {
            return BadRequest(new { message = "JellyfinUserId is required." });
        }

        var result = _adminLinkService.UnlinkUserAsync(request.JellyfinUserId);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// Gets library and role data for the configuration page. Admin-only:
    /// library and role names must not be exposed to unauthenticated callers.
    /// </summary>
    [HttpGet("ConfigurationData")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<IActionResult> GetConfigurationData()
    {
        if (await RequireAdminAsync().ConfigureAwait(false) == null)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Administrator access required." });
        }

        var libraries = _libraryManager.GetVirtualFolders()
            .Select(v => new
            {
                v.ItemId,
                v.Name,
            })
            .OrderBy(v => v.Name)
            .ToArray();

        var roles = Array.Empty<object>();
        var config = DiscordAuthPlugin.Instance?.Configuration;

        if (config != null
            && !string.IsNullOrWhiteSpace(config.ServerId)
            && ulong.TryParse(config.ServerId, NumberStyles.None, CultureInfo.InvariantCulture, out var serverId)
            && _discordBotService.Client != null)
        {
            var guild = _discordBotService.Client.GetGuild(serverId);
            if (guild != null)
            {
                roles = guild.Roles
                    .Where(r => !r.IsEveryone)
                    .OrderByDescending(r => r.Position)
                    .Select(r => (object)new
                    {
                        Id = r.Id.ToString(CultureInfo.InvariantCulture),
                        r.Name,
                    })
                    .ToArray();
            }
        }

        return Ok(new
        {
            Libraries = libraries,
            Roles = roles,
        });
    }

    /// <summary>Redirects the user to Discord to authorize sign-in.</summary>
    [HttpGet("Login")]
    public IActionResult Login()
    {
        var config = DiscordAuthPlugin.Instance?.Configuration;
        if (config == null || string.IsNullOrWhiteSpace(config.ClientId))
        {
            return Problem("Discord authentication is not configured.");
        }

        return Redirect(_oauthService.BuildAuthorizeUrl(HttpContext));
    }

    /// <summary>The Discord OAuth2 callback endpoint.</summary>
    [HttpGet("Callback")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<IActionResult> Callback([FromQuery] string code, [FromQuery] string? state)
    {
        var (success, result, isError) = await _oauthService.ProcessCallbackAsync(HttpContext, code, state).ConfigureAwait(false);

        if (!success)
        {
            return Content(HtmlError(result), MediaTypeNames.Text.Html);
        }

        return Redirect($"/DiscordAuth/Complete?code={Uri.EscapeDataString(result)}");
    }

    /// <summary>Serves the login script that renders the Discord sign-in button.</summary>
    [HttpGet("LoginScript")]
    public IActionResult GetLoginScript()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("JellyfinDiscordAuth.Configuration.loginScript.js");
        if (stream == null)
        {
            return NotFound();
        }

        using var reader = new StreamReader(stream);
        return Content(reader.ReadToEnd(), "application/javascript");
    }

    /// <summary>Serves the completion page that exchanges the temporary code for a real token.</summary>
    [HttpGet("Complete")]
    [Produces(MediaTypeNames.Text.Html)]
    public IActionResult Complete()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("JellyfinDiscordAuth.Configuration.callbackPage.html");
        if (stream == null)
        {
            _logger.LogError("Callback page resource not found.");
            return Content(HtmlError("Authentication page is missing."), MediaTypeNames.Text.Html);
        }

        using var reader = new StreamReader(stream);
        return Content(reader.ReadToEnd(), MediaTypeNames.Text.Html);
    }

    /// <summary>Exchanges a temporary code for Jellyfin authentication data.</summary>
    [HttpPost("Exchange")]
    [Produces(MediaTypeNames.Application.Json)]
    public IActionResult Exchange([FromBody] ExchangeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request?.Code))
        {
            return BadRequest(new { message = "Exchange code is required." });
        }

        var session = _oauthService.ExchangeCode(request.Code);
        if (session == null)
        {
            return BadRequest(new { message = "Invalid or expired exchange code." });
        }

        return Ok(new
        {
            accessToken = session.AccessToken,
            userId = session.UserId.ToString(),
            serverId = session.ServerId,
            username = session.Username,
        });
    }

    private static string HtmlError(string message)
    {
        var encoded = System.Net.WebUtility.HtmlEncode(message);
        return "<html>\n<head><title>Error</title>\n"
            + "<script>\nwindow.onload = function () {\n"
            + "    alert(document.getElementById('err').textContent);\n"
            + "    window.location.href = '/web/index.html';\n"
            + "};\n</script>\n</head>\n<body>\n<h1>Error</h1>\n"
            + "<p id=\"err\">" + encoded + "</p>\n</body>\n</html>";
    }
}

/// <summary>Request model for the exchange endpoint.</summary>
public class ExchangeRequest
{
    /// <summary>Gets or sets the temporary exchange code.</summary>
    public string? Code { get; set; }
}

/// <summary>Request model for the admin link endpoint.</summary>
public class LinkUserRequest
{
    /// <summary>Gets or sets the Jellyfin user ID to link.</summary>
    public Guid JellyfinUserId { get; set; }

    /// <summary>Gets or sets the Discord user ID (numeric snowflake).</summary>
    public string? DiscordUserId { get; set; }
}

/// <summary>Request model for the admin unlink endpoint.</summary>
public class UnlinkUserRequest
{
    /// <summary>Gets or sets the Jellyfin user ID to unlink.</summary>
    public Guid JellyfinUserId { get; set; }
}
