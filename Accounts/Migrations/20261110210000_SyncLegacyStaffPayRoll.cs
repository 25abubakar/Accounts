using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110210000_SyncLegacyStaffPayRoll")]
public sealed class SyncLegacyStaffPayRoll : Migration
{
    private static void DeployEmbeddedProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(SyncLegacyStaffPayRoll).Assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        foreach (var batch in Regex.Split(
                     reader.ReadToEnd(),
                     @"^\s*GO\s*$",
                     RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch))
                migrationBuilder.Sql(batch);
        }
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        DeployEmbeddedProcedure(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Payroll_SyncLegacyStaffPayRoll.sql");

        DeployEmbeddedProcedure(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Payroll_GenerateMonthly.sql");

        migrationBuilder.Sql("""
            DECLARE @RunId BIGINT;
            DECLARE @TenantId INT;
            DECLARE run_cursor CURSOR LOCAL FAST_FORWARD FOR
                SELECT pr.Id, pr.TenantId
                FROM dbo.PayrollRuns pr
                ORDER BY pr.Id;
            OPEN run_cursor;
            FETCH NEXT FROM run_cursor INTO @RunId, @TenantId;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                EXEC dbo.usp_Payroll_SyncLegacyStaffPayRoll @TenantId = @TenantId, @PayrollRunId = @RunId;
                FETCH NEXT FROM run_cursor INTO @RunId, @TenantId;
            END
            CLOSE run_cursor;
            DEALLOCATE run_cursor;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Legacy tblStaffPayRoll sync migration cannot be safely rolled back.");
}
