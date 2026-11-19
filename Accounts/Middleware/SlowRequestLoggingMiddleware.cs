using System.Diagnostics;
using System.Globalization;
using Accounts.Diagnostics;

namespace Accounts.Middleware;

/// <summary>
/// Records request arrival separately from completion. Durable lines are written
/// for authentication, health, slow requests, failures, and hangs. Ordinary fast
/// requests keep their timing on Server-Timing and are not written to disk.
/// </summary>
public sealed class SlowRequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<SlowRequestLoggingMiddleware> _logger;
    private readonly IDiagnosticSink _sink;
    private readonly ActiveRequestTracker _tracker;
    private readonly DiagnosticOptions _options;

    public SlowRequestLoggingMiddleware(
        RequestDelegate next,
        ILogger<SlowRequestLoggingMiddleware> logger,
        IDiagnosticSink sink,
        ActiveRequestTracker tracker,
        Microsoft.Extensions.Options.IOptions<DiagnosticOptions> options)
    {
        _next = next;
        _logger = logger;
        _sink = sink;
        _tracker = tracker;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        var kind = ActiveRequestTracker.KindFor(context.Request.Path);
        var correlationId = context.TraceIdentifier;
        _tracker.Enter(correlationId, kind);
        if (ShouldTrace(kind))
            _sink.TryWrite(Build(context, "start", kind, 0));

        context.Response.OnStarting(() =>
        {
            var dbMs = Convert.ToInt64(context.Items[RequestTimingKeys.DatabaseMilliseconds] ?? 0L, CultureInfo.InvariantCulture);
            var actionMs = Convert.ToInt64(context.Items[RequestTimingKeys.ActionMilliseconds] ?? 0L, CultureInfo.InvariantCulture);
            context.Response.Headers["Server-Timing"] = string.Format(
                CultureInfo.InvariantCulture,
                "app;dur={0:F1}, action;dur={1:F1}, db;dur={2:F1}",
                stopwatch.Elapsed.TotalMilliseconds,
                actionMs,
                dbMs);
            context.Response.Headers["X-Correlation-Id"] = correlationId;
            return Task.CompletedTask;
        });

        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            context.Items["ltms.faulted"] = true;
            RequestTrace.Confirm(context, FailureClassifier.FromException(ex));
            throw;
        }
        finally
        {
            stopwatch.Stop();
            var totalMs = stopwatch.ElapsedMilliseconds;
            _tracker.Exit(correlationId, kind);
            var failed = context.Response.StatusCode >= 500 || context.Response.StatusCode == 499;
            if (ShouldTrace(kind) || totalMs >= _options.SlowRequestMilliseconds || failed || context.Items[RequestTrace.CategoryKey] != null)
                _sink.TryWrite(Build(context, "end", kind, totalMs));

            if (totalMs >= _options.SlowRequestMilliseconds)
            {
                _logger.LogWarning(
                    "Slow request {Method} {Path} returned {StatusCode} in {ElapsedMilliseconds} ms. " +
                    "ActionMs={ActionMilliseconds} DatabaseMs={DatabaseMilliseconds} DatabaseCommands={DatabaseCommands} " +
                    "Database={Database} BeforeActionMs={BeforeActionMilliseconds} TraceId={TraceId} Subject={Subject} Category={Category} Confidence={Confidence}",
                    context.Request.Method,
                    context.Request.Path.Value,
                    context.Response.StatusCode,
                    totalMs,
                    (long)(context.Items[RequestTimingKeys.ActionMilliseconds] ?? 0L),
                    (long)(context.Items[RequestTimingKeys.DatabaseMilliseconds] ?? 0L),
                    context.Items[RequestTimingKeys.DatabaseCommands] ?? 0,
                    context.Items[RequestTimingKeys.DatabaseName] ?? "none",
                    Math.Max(0, totalMs - (long)(context.Items[RequestTimingKeys.ActionMilliseconds] ?? 0L)),
                    correlationId,
                    RequestTrace.Subject(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, _options.SubjectKey),
                    context.Items[RequestTrace.CategoryKey] ?? string.Empty,
                    context.Items[RequestTrace.ConfidenceKey] ?? FailureClassifier.ConfidenceUnknown);
            }
        }
    }

    private bool ShouldTrace(string kind)
    {
        if (!_options.Enabled)
            return false;
        if (_options.TraceAllRequests)
            return true;
        return kind is "login" or "refresh" or "logout" or "health";
    }

    private DiagnosticEvent Build(HttpContext context, string eventKind, string kind, long durationMs)
    {
        var status = eventKind == "start" ? 0 : context.Response.StatusCode;
        if (context.Items["ltms.faulted"] as bool? == true && status < 400)
            status = StatusCodes.Status500InternalServerError;
        var category = context.Items[RequestTrace.CategoryKey] as string ?? string.Empty;
        var confidence = context.Items[RequestTrace.ConfidenceKey] as string ?? FailureClassifier.ConfidenceUnknown;
        if (context.Response.StatusCode == 499 && string.IsNullOrEmpty(category))
        {
            category = FailureClassifier.Cancellation;
            confidence = FailureClassifier.Confirmed;
        }

        return new DiagnosticEvent(
            eventKind,
            FailureClassifier.Scrub(context.TraceIdentifier),
            context.Request.Method,
            FailureClassifier.Scrub(context.Request.Path.Value),
            status,
            durationMs,
            (long)(context.Items[RequestTimingKeys.ActionMilliseconds] ?? 0L),
            (long)(context.Items[RequestTimingKeys.DatabaseMilliseconds] ?? 0L),
            (int)(context.Items[RequestTimingKeys.DatabaseCommands] ?? 0),
            (long)(context.Items[RequestTimingKeys.ConnectionMilliseconds] ?? 0L),
            (long)(context.Items[RequestTrace.LockMilliseconds] ?? 0L),
            category,
            confidence,
            RequestTrace.FormatStages(context),
            context.Items[RequestTimingKeys.SlowestProcedure] as string ?? string.Empty,
            context.Items[RequestTimingKeys.DatabaseName] as string ?? string.Empty,
            kind is "login" or "refresh" or "logout"
                ? RequestTrace.Subject(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, _options.SubjectKey)
                : string.Empty,
            _tracker.Active,
            _tracker.Logins,
            _tracker.Refreshes);
    }
}
