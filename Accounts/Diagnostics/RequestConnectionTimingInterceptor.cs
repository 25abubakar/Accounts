using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Accounts.Diagnostics;

/// <summary>Times opening a pooled connection. The connection string and SQL text are not stored.</summary>
public sealed class RequestConnectionTimingInterceptor : DbConnectionInterceptor
{
    private sealed class Sample
    {
        public readonly Stopwatch Watch = new();
        public int Active;
    }

    private static readonly ConditionalWeakTable<DbConnection, Sample> Watches = new();
    private readonly IHttpContextAccessor _http;

    public RequestConnectionTimingInterceptor(IHttpContextAccessor http) => _http = http;

    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        Start(connection);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Start(connection);
        return ValueTask.FromResult(result);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Stop(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Stop(connection);
        return Task.CompletedTask;
    }

    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData)
    {
        Stop(connection);
        var http = _http.HttpContext;
        if (http != null)
            RequestTrace.Confirm(http, FailureClassifier.FromException(eventData.Exception));
    }

    public override Task ConnectionFailedAsync(DbConnection connection, ConnectionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        ConnectionFailed(connection, eventData);
        return Task.CompletedTask;
    }

    private static void Start(DbConnection connection)
    {
        if (!Watches.TryGetValue(connection, out var sample))
        {
            sample = new Sample();
            Watches.Add(connection, sample);
        }
        sample.Watch.Restart();
        Interlocked.Exchange(ref sample.Active, 1);
    }

    private void Stop(DbConnection connection)
    {
        if (!Watches.TryGetValue(connection, out var sample))
            return;
        if (Interlocked.Exchange(ref sample.Active, 0) != 1)
            return;
        sample.Watch.Stop();
        var http = _http.HttpContext;
        if (http == null)
            return;
        var elapsed = (long)(http.Items[RequestTimingKeys.ConnectionMilliseconds] ?? 0L);
        http.Items[RequestTimingKeys.ConnectionMilliseconds] = elapsed + sample.Watch.ElapsedMilliseconds;
        if (!string.IsNullOrWhiteSpace(connection.Database))
            http.Items[RequestTimingKeys.DatabaseName] = connection.Database;
    }
}
