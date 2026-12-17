using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261130174500_RepairRoznamchaApprovedCurrentStatus")]
public sealed class RepairRoznamchaApprovedCurrentStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            SET ANSI_NULLS ON;
            SET QUOTED_IDENTIFIER ON;
            SET ANSI_PADDING ON;
            SET ANSI_WARNINGS ON;
            SET ARITHABORT ON;
            SET CONCAT_NULL_YIELDS_NULL ON;
            SET NUMERIC_ROUNDABORT OFF;

            DECLARE @ApprovedStatusId int = (
                SELECT TOP (1) Id
                FROM PlatformSettings.Statuses
                WHERE IsActive = 1 AND UPPER(Name) IN (N'APPROVED', N'APPROVE')
                ORDER BY CASE WHEN UPPER(Name) = N'APPROVED' THEN 0 ELSE 1 END, Id);

            IF @ApprovedStatusId IS NOT NULL
            BEGIN
                -- Old builds wrote the Approved action without its StatusId.
                UPDATE dbo.RoznamchaEntryProcessLogs
                SET StatusId = @ApprovedStatusId
                WHERE StatusId IS NULL AND UPPER(Action) = N'APPROVED';

                ;WITH LatestWorkflowLog AS
                (
                    SELECT
                        logRow.RoznamchaEntryId,
                        logRow.Action,
                        logRow.StatusId,
                        ROW_NUMBER() OVER (
                            PARTITION BY logRow.RoznamchaEntryId
                            ORDER BY logRow.ProcessedOnUtc DESC, logRow.Id DESC) AS RowNumber
                    FROM dbo.RoznamchaEntryProcessLogs logRow
                )
                UPDATE entry
                SET
                    entry.EnterStatusId = @ApprovedStatusId,
                    entry.IsApproved = 1,
                    entry.IsLocked = 0
                FROM dbo.RoznamchaEntries entry
                INNER JOIN LatestWorkflowLog latest
                    ON latest.RoznamchaEntryId = entry.Id
                   AND latest.RowNumber = 1
                LEFT JOIN PlatformSettings.Statuses currentStatus
                    ON currentStatus.Id = entry.EnterStatusId
                WHERE entry.IsDeleted = 0
                  AND entry.IsSettled = 0
                  AND UPPER(latest.Action) = N'APPROVED'
                  AND UPPER(COALESCE(currentStatus.Name, N'')) NOT IN (N'SETTLED', N'DELETED')
                  -- A later Approved log must never revive a terminal settlement.
                  -- Only the explicit Unsettle workflow may reopen it.
                  AND NOT EXISTS
                  (
                      SELECT 1
                      FROM dbo.RoznamchaEntryProcessLogs settlement
                      WHERE settlement.RoznamchaEntryId = entry.Id
                        AND (settlement.StatusId = 20 OR UPPER(settlement.Action) LIKE N'SETTLED%')
                        AND NOT EXISTS
                        (
                            SELECT 1
                            FROM dbo.RoznamchaEntryProcessLogs reversal
                            WHERE reversal.RoznamchaEntryId = entry.Id
                              AND UPPER(reversal.Action) IN (N'SETTLEMENTREVERSED', N'UNSETTLED')
                              AND reversal.ProcessedOnUtc > settlement.ProcessedOnUtc
                        )
                  );
            END
            """);
    }
}
