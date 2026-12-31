using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261231121000_RestoreCopayManualSettleOldStatus")]
public sealed class RestoreCopayManualSettleOldStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE s
            SET StatusId = restoreStatus.StatusId
            FROM dbo.CopayStatements s
            INNER JOIN dbo.Tenants t ON t.Id = s.TenantId
            OUTER APPLY (
                SELECT TOP (1) legacy.StatusId
                FROM dbo.tblCopayStatment legacy
                WHERE legacy.Ref = s.Ref
                  AND legacy.OrganizationId = t.LegacyOrganizationId
                  AND legacy.StatusId IN (1081, 1082, 1083, 1087)
            ) legacyRow
            OUTER APPLY (
                SELECT TOP (1) l.LinkType, l.TargetCopayStatementId
                FROM dbo.CopaySettlementLinks l
                WHERE l.TenantId = s.TenantId
                  AND l.IsActive = 1
                  AND (l.SourceCopayStatementId = s.Id OR l.TargetCopayStatementId = s.Id)
                ORDER BY l.Id DESC
            ) link
            OUTER APPLY (
                SELECT TOP (1) cat.Name AS CategoryName
                FROM dbo.RoznamchaEntries e
                LEFT JOIN dbo.AccountsCategories cat ON cat.Id = e.CategoryId AND cat.TenantId = e.TenantId
                WHERE e.TenantId = s.TenantId
                  AND (
                        e.Id = s.MatchedRoznamchaEntryId
                        OR e.Ref = LEFT(ISNULL(s.CopayRef, N''), CHARINDEX(N',', ISNULL(s.CopayRef, N'') + N',') - 1)
                  )
                ORDER BY CASE WHEN e.Id = s.MatchedRoznamchaEntryId THEN 0 ELSE 1 END, e.Id
            ) receipt
            CROSS APPLY (
                SELECT CAST(
                    CASE
                        WHEN legacyRow.StatusId IS NOT NULL THEN legacyRow.StatusId
                        WHEN link.TargetCopayStatementId = s.Id THEN 1082
                        WHEN link.LinkType = N'STATEMENT_TO_BANK' THEN 1081
                        WHEN link.LinkType = N'STATEMENT_TO_COPAY_EXCEL' THEN 1087
                        WHEN link.LinkType IN (N'STATEMENT_TO_BILLING', N'STATEMENT_TO_MACHINE', N'STATEMENT_TO_MERCHANT') THEN 1083
                        WHEN receipt.CategoryName = N'Billing' THEN 1083
                        WHEN receipt.CategoryName = N'Copay' THEN 1082
                        ELSE 1083
                    END AS int) AS StatusId
            ) restoreStatus
            WHERE s.StatusId = 1066
              AND s.IsManual = 1
              AND s.IsSettled = 1
              AND NOT (
                    t.OrganizationTreeId = 204
                    AND EXISTS (
                        SELECT 1
                        FROM dbo.AccountsChartAccounts a
                        WHERE a.TenantId = s.TenantId
                          AND a.Id = s.AcctId
                          AND a.AccountName LIKE N'%Unaccounted%')
              );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
