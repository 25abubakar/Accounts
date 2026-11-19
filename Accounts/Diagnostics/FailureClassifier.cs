using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Accounts.Diagnostics;

public static class FailureClassifier
{
    public const string SqlTimeout = "sql_timeout";
    public const string SqlDeadlock = "sql_deadlock";
    public const string SqlConnection = "sql_connection_acquisition_failure";
    public const string Authentication = "authentication_validation_failure";
    public const string TokenRefresh = "token_refresh_failure";
    public const string SemaphoreWait = "semaphore_wait_timeout";
    public const string Cancellation = "application_cancellation";
    public const string Startup = "iis_startup_failure";
    public const string External = "external_dependency_failure";
    public const string WorkerRestart = "worker_restart";
    public const string HttpTimeout = "http_request_timeout";
    public const string Unknown = "unknown_failure";

    public const string Confirmed = "Confirmed";
    public const string Suspected = "Suspected";
    public const string ConfidenceUnknown = "Unknown";

    public static string FromException(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is OperationCanceledException)
                return Cancellation;
            if (current is TimeoutException)
                return HttpTimeout;
            if (current is SqlException sql)
                return FromSqlNumber(sql.Number);
        }

        return Unknown;
    }

    public static string FromSqlNumber(int number) => number switch
    {
        -2 => SqlTimeout,
        1205 => SqlDeadlock,
        53 or -1 or 2 or 233 or 258 or 10053 or 10054 or 10060 or 4060 or 18456 or 64 => SqlConnection,
        _ => Unknown
    };

    public static string? SafeProcedure(DbCommand command)
    {
        var text = command.CommandText?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;

        if (command.CommandType == CommandType.StoredProcedure)
            return SafeName(text);

        var match = Regex.Match(
            text,
            @"^EXEC\s+(?:dbo\.)?\[?([A-Za-z_][A-Za-z0-9_]*)\]?(?:\s+@\w+)?\s*;?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static string Scrub(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var scrubbed = Regex.Replace(value, @"(?i)(password|pwd|secret|token|cookie|authorization)\s*[:=]\s*\S+", "$1=[redacted]");
        scrubbed = Regex.Replace(scrubbed, @"(?i)bearer\s+\S+", "Bearer [redacted]");
        if (scrubbed.Length > 180)
            scrubbed = scrubbed[..180];
        return scrubbed;
    }

    private static string? SafeName(string text)
    {
        var bare = text.Trim().Trim('[', ']');
        if (bare.Length is 0 or > 128)
            return null;
        foreach (var character in bare)
        {
            if (!char.IsLetterOrDigit(character) && character is not '.' and not '_')
                return null;
        }

        return bare;
    }
}
