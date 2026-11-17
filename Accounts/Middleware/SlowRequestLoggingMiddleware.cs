using System.Diagnostics;
using System.Security.Claims;

namespace Accounts.Middleware;

/// <summary>
/// Records the exact API route and duration responsible for live-server
/// latency. This intentionally logs paths, not query strings or request bodies.
/// </summary>
public sealed class SlowRequestLoggingMiddleware
{
    private const long SlowRequestMilliseconds = 1_000;
    private readonly RequestDelegate _next;
    private readonly ILogger<SlowRequestLoggingMiddleware> _logger;

    public SlowRequestLoggingMiddleware(
        RequestDelegate next,
        ILogger<SlowRequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["Server-Timing"] = $"app;dur={stopwatch.Elapsed.TotalMilliseconds:F1}";
            return Task.CompletedTask;
        });

        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            if (stopwatch.ElapsedMilliseconds >= SlowRequestMilliseconds)
            {
                _logger.LogWarning(
                    "Slow request {Method} {Path} returned {StatusCode} in {ElapsedMilliseconds} ms. " +
                    "TraceId={TraceId} UserId={UserId}",
                    context.Request.Method,
                    context.Request.Path.Value,
                    context.Response.StatusCode,
                    stopwatch.ElapsedMilliseconds,
                    context.TraceIdentifier,
                    context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous");
            }
        }
    }
}
