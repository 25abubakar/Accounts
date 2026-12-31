using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261231120000_RestrictManualSettleToSaascUnaccounted")]
public sealed class RestrictManualSettleToSaascUnaccounted : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Step 1: remove M Settle from Lal Technologies, OrganizationTree 4.
        // Step 2: keep M Settle commented off for OrganizationTree 1, 5, 207, 220, 223.
        // Step 3: SAASC OrganizationTree 204 keeps M Settle only on Unaccounted accounts.
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Accounts_CustomerLedger_List.sql");
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Accounts_RoznamchaUpdate_List.sql");
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Accounts_PaymentRoz_List.sql");
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Billing_ReceiptRoz_List.sql");

        migrationBuilder.Sql("""
            DECLARE @mSettle int =
                (SELECT TOP (1) Id FROM PlatformSettings.Statuses WHERE Name = N'M Settle' ORDER BY Id);
            IF @mSettle IS NULL
                SET @mSettle = 1103;

            UPDATE e
            SET EnterStatusId = COALESCE(prev.StatusId, 20)
            FROM dbo.RoznamchaEntries e
            INNER JOIN dbo.Tenants t ON t.Id = e.TenantId
            OUTER APPLY (
                SELECT TOP (1) l.StatusId
                FROM dbo.RoznamchaEntryProcessLogs l
                WHERE l.RoznamchaEntryId = e.Id
                  AND l.StatusId IN (20, 1066)
                ORDER BY l.ProcessedOnUtc DESC, l.Id DESC
            ) prev
            WHERE e.EnterStatusId = @mSettle
              AND NOT (
                    t.OrganizationTreeId = 204
                    AND EXISTS (
                        SELECT 1
                        FROM dbo.AccountsChartAccounts a
                        WHERE a.TenantId = e.TenantId
                          AND a.Id IN (e.FromAccountId, e.ToAccountId)
                          AND a.AccountName LIKE N'%Unaccounted%')
              );

            UPDATE s
            SET StatusId = CASE WHEN s.IsManual = 1 THEN 1066 ELSE 20 END
            FROM dbo.CopayStatements s
            INNER JOIN dbo.Tenants t ON t.Id = s.TenantId
            WHERE s.StatusId = @mSettle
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
