using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261112110000_AddLegacyRoznamchaProcessLogCompatibilityView")]
public sealed class AddLegacyRoznamchaProcessLogCompatibilityView : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR ALTER VIEW dbo.tblRoznamchaEntryProcessLog
            AS
            SELECT
                CONVERT(bigint, COALESCE(l.LegacyLogId, TRY_CONVERT(int, l.Id))) AS Id,
                CASE WHEN l.LegacyLogId IS NOT NULL THEN l.LegacyEntryId ELSE TRY_CONVERT(int, l.RoznamchaEntryId) END AS EntryId,
                CASE WHEN l.LegacyLogId IS NOT NULL THEN l.LegacyEntryRef ELSE e.Ref END AS EntryRef,
                CASE WHEN l.LegacyLogId IS NOT NULL THEN l.LegacyOrganizationId ELSE t.LegacyOrganizationId END AS OrganizationId,
                l.StatusId,
                l.ProcessedOnUtc AS ProcessDate,
                l.Notes AS Remarks,
                l.LegacyProcessId AS ProcessId,
                l.ProcessedByUserId AS CreatedBy,
                COALESCE(l.LegacyCreatedOnUtc, l.ProcessedOnUtc) AS CreatedDate,
                l.LegacyUpdatedByUserId AS UpdatedBy,
                l.LegacyUpdatedOnUtc AS UpdatedDate,
                CONVERT(datetime2, l.RemindDate) AS Remind_Date,
                l.LegacySettledEntryRef AS SettledEntryRef,
                l.NewCheckNo,
                l.OldCheckNo
            FROM dbo.RoznamchaEntryProcessLogs l
            LEFT JOIN dbo.RoznamchaEntries e ON e.Id = l.RoznamchaEntryId
            LEFT JOIN dbo.Tenants t ON t.Id = l.TenantId;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP VIEW IF EXISTS dbo.tblRoznamchaEntryProcessLog;");
}
