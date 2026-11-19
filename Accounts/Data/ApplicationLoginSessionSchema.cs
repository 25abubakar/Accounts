using Microsoft.EntityFrameworkCore;

namespace Accounts.Data;

public static class ApplicationLoginSessionSchema
{
    public const string MigrationId = "20260722123000_AddApplicationLoginSessions";
    private static readonly SemaphoreSlim LocalGate = new(1, 1);

    // Once the schema is verified for this process lifetime, skip the SQL check.
    private static volatile bool _ensured;

    public static async Task EnsureCreatedAsync(ApplicationDbContext db, CancellationToken ct = default)
    {
        if (_ensured) return;

        await LocalGate.WaitAsync(ct);
        try
        {
            if (_ensured) return;

            // The table, indexes, and foreign keys belong to the EF migration.
            // Do not take a session-owned application lock or run DDL during login:
            // a cancelled command returns its connection to the pool with that lock
            // still held, and the next login can wait 15 seconds and then fail.
            var tableExists = await db.Database
                .SqlQueryRaw<int>(
                    "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.ApplicationLoginSessions', N'U') IS NULL THEN 0 ELSE 1 END AS int) AS [Value]")
                .SingleAsync(ct);
            if (tableExists != 1)
            {
                throw new InvalidOperationException(
                    "dbo.ApplicationLoginSessions is missing. Apply EF migration " +
                    MigrationId + " before starting the API. Login does not create this table.");
            }

            _ensured = true;
        }
        finally
        {
            LocalGate.Release();
        }
    }
}
