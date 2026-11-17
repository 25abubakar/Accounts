using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261111160000_RepairLegacyRoznamchaOrphanAccount")]
public sealed class RepairLegacyRoznamchaOrphanAccount : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF NOT EXISTS (SELECT 1 FROM dbo.AccountsChartAccounts WHERE Id = 10855)
            BEGIN
                SET IDENTITY_INSERT dbo.AccountsChartAccounts ON;
                INSERT dbo.AccountsChartAccounts
                (
                    Id, TenantId, AccountNumber, AccountName, CategoryId, IsActive, AccountCode,
                    AccountLimit, AccountReference, Address, Attachment, BalanceAmount,
                    BankAccountNumber, BudgetAmount, CnicNtn, CreatedByUserId, CreatedOnUtc,
                    Credit, Debit, Description, DesignationId, Email, FullName, IsInventory,
                    IsStaff, IsStatement, ParentId, PersonId, Phone, StatusId,
                    UpdatedByUserId, UpdatedOnUtc, UsedAmount, Photo
                )
                VALUES
                (
                    10855, 2, N'LEG-MISSING-10855', N'Legacy Account 10855 (missing master)', NULL, 0, NULL,
                    0, N'LEG-MISSING-10855', NULL, NULL, 0, NULL, 0, NULL,
                    N'Legacy Roznamcha consolidation', SYSUTCDATETIME(), 0, 0,
                    N'Placeholder retained because LTAccount journal referenced an account master that no longer existed.',
                    NULL, NULL, NULL, 0, 0, 0, NULL, NULL, NULL, 11, NULL, NULL, 0, NULL
                );
                SET IDENTITY_INSERT dbo.AccountsChartAccounts OFF;
            END;

            ALTER TABLE dbo.RoznamchaEntries WITH CHECK CHECK CONSTRAINT ALL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("The placeholder preserves an otherwise orphaned historical journal relationship.");
}
