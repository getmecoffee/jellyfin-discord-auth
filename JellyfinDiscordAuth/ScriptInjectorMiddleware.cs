using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth;

/// <summary>
/// Intercepts index.html responses and injects the Discord login script tag.
/// The injected script only renders a "Sign in with Discord" button.
/// </summary>
public class ScriptInjectorMiddleware
{
    private const string ScriptTag = "<script src=\"../DiscordAuth/LoginScript\"></script>";

    private readonly RequestDelegate _next;
    private readonly ILogger<ScriptInjectorMiddleware> _logger;

    public ScriptInjectorMiddleware(RequestDelegate next, ILogger<ScriptInjectorMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Processes the HTTP request, injecting the script into index.html responses.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        if (!IsIndexHtmlRequest(path))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        context.Features.Set<IHttpsCompressionFeature>(null);
        context.Request.Headers.Remove("Accept-Encoding");
        context.Request.Headers.Remove("If-None-Match");
        context.Request.Headers.Remove("If-Modified-Since");

        var originalBodyStream = context.Response.Body;
        using var memoryStream = new MemoryStream();
        context.Response.Body = memoryStream;

        await _next(context).ConfigureAwait(false);

        if (context.Response.StatusCode is StatusCodes.Status304NotModified or StatusCodes.Status204NoContent)
        {
            context.Response.Body = originalBodyStream;
            return;
        }

        if (context.Response.StatusCode < 200 || context.Response.StatusCode >= 300)
        {
            memoryStream.Seek(0, SeekOrigin.Begin);
            context.Response.Body = originalBodyStream;
            await memoryStream.CopyToAsync(originalBodyStream).ConfigureAwait(false);
            return;
        }

        memoryStream.Seek(0, SeekOrigin.Begin);

        var contentType = context.Response.ContentType ?? string.Empty;
        if (!contentType.Contains("text/html", System.StringComparison.OrdinalIgnoreCase))
        {
            await memoryStream.CopyToAsync(originalBodyStream).ConfigureAwait(false);
            context.Response.Body = originalBodyStream;
            return;
        }

        var body = await new StreamReader(memoryStream, Encoding.UTF8).ReadToEndAsync().ConfigureAwait(false);

        if (!body.Contains(ScriptTag, System.StringComparison.Ordinal))
        {
            var bodyCloseIndex = body.LastIndexOf("</body>", System.StringComparison.OrdinalIgnoreCase);
            if (bodyCloseIndex != -1)
            {
                body = body.Insert(bodyCloseIndex, ScriptTag + "\n");
                _logger.LogDebug("Discord Auth script injected into index.html response.");
            }
        }

        var resultBytes = Encoding.UTF8.GetBytes(body);

        context.Response.Headers.Remove("Content-Encoding");
        context.Response.Headers.Remove("ETag");
        context.Response.Headers.Remove("Last-Modified");
        context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        context.Response.Headers["Pragma"] = "no-cache";
        context.Response.Headers["Expires"] = "-1";

        context.Response.Body = originalBodyStream;
        context.Response.ContentLength = resultBytes.Length;
        await originalBodyStream.WriteAsync(resultBytes).ConfigureAwait(false);
    }

    private static bool IsIndexHtmlRequest(string path) =>
        path.Equals("/", System.StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("/index.html", System.StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("/web/", System.StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("/web", System.StringComparison.OrdinalIgnoreCase);
}
