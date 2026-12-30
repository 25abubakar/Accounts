using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261229160000_ReceiptRozNeverBlankStatus")]
public sealed class ReceiptRozNeverBlankStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "Accounts.Sql.StoredProcedures.usp_Accounts_PaymentRoz_List.sql")
            ?? throw new InvalidOperationException("Missing embedded payment roz list procedure.");
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(
                     sql, @"^\s*GO\s*$",
                     System.Text.RegularExpressions.RegexOptions.Multiline |
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch)) migrationBuilder.Sql(batch);
        }

        migrationBuilder.Sql("""
            SET NOCOUNT ON;
            DECLARE @ReceiptProcessId INT = (
                SELECT TOP (1) Id FROM PlatformSettings.Processes
                WHERE IsActive = 1 AND Name = N'Receipt');
            DECLARE @EnteredStatusId INT = 14;
            DECLARE @ApprovedStatusId INT = 18;
            DECLARE @User NVARCHAR(64) = N'Repair_ReceiptStatus_T3';

            IF OBJECT_ID('tempdb..#BadReceipt') IS NOT NULL DROP TABLE #BadReceipt;
            SELECT e.Id, e.TenantId, e.EnterStatusId, e.IsApproved, e.IsSettled
            INTO #BadReceipt
            FROM dbo.RoznamchaEntries e
            WHERE e.RoznamchaTypeId = 2
              AND e.IsDeleted = 0
              AND (
                    e.EnterStatusId IS NULL
                    OR NOT EXISTS (
                        SELECT 1
                        FROM PlatformSettings.ProcessStatuses ps
                        WHERE ps.ProcessId = @ReceiptProcessId
                          AND ps.StatusId = e.EnterStatusId)
                  );

            IF OBJECT_ID('tempdb..#Resolved') IS NOT NULL DROP TABLE #Resolved;
            ;WITH Latest AS (
                SELECT l.RoznamchaEntryId, l.StatusId,
                       ROW_NUMBER() OVER (PARTITION BY l.RoznamchaEntryId ORDER BY l.ProcessedOnUtc DESC, l.Id DESC) rn
                FROM dbo.RoznamchaEntryProcessLogs l
                INNER JOIN #BadReceipt b ON b.Id = l.RoznamchaEntryId
                INNER JOIN PlatformSettings.ProcessStatuses ps
                    ON ps.ProcessId = @ReceiptProcessId AND ps.StatusId = l.StatusId
            ),
            LastOpen AS (
                SELECT l.RoznamchaEntryId, l.StatusId,
                       ROW_NUMBER() OVER (PARTITION BY l.RoznamchaEntryId ORDER BY l.ProcessedOnUtc DESC, l.Id DESC) rn
                FROM dbo.RoznamchaEntryProcessLogs l
                INNER JOIN #BadReceipt b ON b.Id = l.RoznamchaEntryId
                INNER JOIN PlatformSettings.ProcessStatuses ps
                    ON ps.ProcessId = @ReceiptProcessId AND ps.StatusId = l.StatusId
                WHERE l.StatusId <> 20
            )
            SELECT
                b.Id,
                b.TenantId,
                CASE
                    WHEN b.IsSettled = 1 THEN 20
                    WHEN latest.StatusId IS NOT NULL AND latest.StatusId <> 20 THEN latest.StatusId
                    WHEN lastOpen.StatusId IS NOT NULL THEN lastOpen.StatusId
                    WHEN b.IsApproved = 1 THEN @ApprovedStatusId
                    ELSE @EnteredStatusId
                END AS StatusId
            INTO #Resolved
            FROM #BadReceipt b
            LEFT JOIN Latest latest ON latest.RoznamchaEntryId = b.Id AND latest.rn = 1
            LEFT JOIN LastOpen lastOpen ON lastOpen.RoznamchaEntryId = b.Id AND lastOpen.rn = 1;

            UPDATE e
            SET e.EnterStatusId = r.StatusId,
                e.IsApproved = CASE WHEN r.StatusId = @ApprovedStatusId THEN 1 ELSE e.IsApproved END,
                e.UpdatedByUserId = @User,
                e.UpdatedOnUtc = SYSUTCDATETIME()
            FROM dbo.RoznamchaEntries e
            INNER JOIN #Resolved r ON r.Id = e.Id;

            INSERT INTO dbo.RoznamchaEntryProcessLogs
                (TenantId, RoznamchaEntryId, Action, Notes, StatusId, ProcessedByUserId, ProcessedOnUtc)
            SELECT r.TenantId, r.Id, N'StatusUpdated',
                   N'Restored receipt status after blank or attendance EnterStatusId.',
                   r.StatusId, @User, SYSUTCDATETIME()
            FROM #Resolved r;
            """);
    }
}
