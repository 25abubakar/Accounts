using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261214160000_FixCustomerLedgerRunningBalance")]
public sealed class FixCustomerLedgerRunningBalance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Accounts_CustomerLedger_List.sql");

        migrationBuilder.Sql(
            """
            IF NOT EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'dbo.RoznamchaEntries')
                  AND name = N'IX_RoznamchaEntries_Ledger_From')
            BEGIN
                CREATE INDEX IX_RoznamchaEntries_Ledger_From
                    ON dbo.RoznamchaEntries (TenantId, FromAccountId, TransDate, Id)
                    INCLUDE (ToAccountId, Amount, UsdAmount, IsShow, IsDeleted, IsLedger, LegacyOrganizationId);
            END;

            IF NOT EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'dbo.RoznamchaEntries')
                  AND name = N'IX_RoznamchaEntries_Ledger_To')
            BEGIN
                CREATE INDEX IX_RoznamchaEntries_Ledger_To
                    ON dbo.RoznamchaEntries (TenantId, ToAccountId, TransDate, Id)
                    INCLUDE (FromAccountId, Amount, UsdAmount, IsShow, IsDeleted, IsLedger, LegacyOrganizationId);
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'dbo.RoznamchaEntries')
                  AND name = N'IX_RoznamchaEntries_Ledger_From')
                DROP INDEX IX_RoznamchaEntries_Ledger_From ON dbo.RoznamchaEntries;

            IF EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'dbo.RoznamchaEntries')
                  AND name = N'IX_RoznamchaEntries_Ledger_To')
                DROP INDEX IX_RoznamchaEntries_Ledger_To ON dbo.RoznamchaEntries;
            """);
    }
}
