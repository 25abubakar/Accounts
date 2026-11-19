using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Accounts.Diagnostics;

/// <summary>
/// Adds database command time to the current HTTP request. SQL text and parameter values are not stored.
/// </summary>
public sealed class RequestDatabaseTimingInterceptor : DbCommandInterceptor
{
    private sealed class Sample
    {
        public readonly Stopwatch Watch = new();
        public int Active;
    }

    private static readonly ConditionalWeakTable<DbCommand, Sample> Watches = new();
    private readonly IHttpContextAccessor _http;

    public RequestDatabaseTimingInterceptor(IHttpContextAccessor http) => _http = http;

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Start(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Start(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Stop(command);
        return base.ReaderExecuted(command, eventData, result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Stop(command);
        return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Start(command);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Start(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Stop(command);
        return base.NonQueryExecuted(command, eventData, result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Stop(command);
        return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Start(command);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Start(command);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Stop(command);
        return base.ScalarExecuted(command, eventData, result);
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Stop(command);
        return base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
    {
        Stop(command);
        NoteFailure(command, eventData.Exception);
    }

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        CommandFailed(command, eventData);
        return Task.CompletedTask;
    }

    private static void Start(DbCommand command)
    {
        if (!Watches.TryGetValue(command, out var sample))
        {
            sample = new Sample();
            Watches.Add(command, sample);
        }
        sample.Watch.Restart();
        Interlocked.Exchange(ref sample.Active, 1);
    }

    private void Stop(DbCommand command)
    {
        if (!Watches.TryGetValue(command, out var sample))
            return;
        // Sync and async completion callbacks can both run. Count the command once.
        if (Interlocked.Exchange(ref sample.Active, 0) != 1)
            return;
        sample.Watch.Stop();
        var http = _http.HttpContext;
        if (http == null)
            return;
        var elapsed = (long)(http.Items[RequestTimingKeys.DatabaseMilliseconds] ?? 0L);
        http.Items[RequestTimingKeys.DatabaseMilliseconds] = elapsed + sample.Watch.ElapsedMilliseconds;
        http.Items[RequestTimingKeys.DatabaseCommands] = (int)(http.Items[RequestTimingKeys.DatabaseCommands] ?? 0) + 1;
        if (!string.IsNullOrWhiteSpace(command.Connection?.Database))
            http.Items[RequestTimingKeys.DatabaseName] = command.Connection.Database;
        var procedure = FailureClassifier.SafeProcedure(command);
        var slowest = (long)(http.Items[RequestTimingKeys.SlowestCommandMilliseconds] ?? 0L);
        if (procedure != null && sample.Watch.ElapsedMilliseconds >= slowest)
        {
            http.Items[RequestTimingKeys.SlowestCommandMilliseconds] = sample.Watch.ElapsedMilliseconds;
            http.Items[RequestTimingKeys.SlowestProcedure] = procedure;
        }
    }

    private void NoteFailure(DbCommand command, Exception exception)
    {
        var http = _http.HttpContext;
        if (http == null || exception is not SqlException)
            return;
        RequestTrace.Confirm(http, FailureClassifier.FromException(exception));
        var procedure = FailureClassifier.SafeProcedure(command);
        if (procedure != null)
            http.Items[RequestTimingKeys.SlowestProcedure] = procedure;
    }
}

public static class RequestTimingKeys
{
    public const string DatabaseMilliseconds = "ltms.dbMs";
    public const string DatabaseCommands = "ltms.dbCount";
    public const string DatabaseName = "ltms.dbName";
    public const string ActionMilliseconds = "ltms.actionMs";
    public const string ConnectionMilliseconds = "ltms.connMs";
    public const string SlowestCommandMilliseconds = "ltms.slowSqlMs";
    public const string SlowestProcedure = "ltms.procedure";
}
