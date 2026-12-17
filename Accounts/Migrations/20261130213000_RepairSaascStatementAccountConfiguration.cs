using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

/// <summary>
/// Restores the statement-account fields that exist on LTAccounts organization 204
/// but were missing from the tenant-3 account-master import. The original account
/// ids are retained because BankStatements and RoznamchaEntries reference them.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261130213000_RepairSaascStatementAccountConfiguration")]
public sealed class RepairSaascStatementAccountConfiguration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE account
        SET
            account.IsStatement = 1,
            account.BankAccountNumber = source.BankAccountNumber,
            account.AccountReference = source.AccountReference,
            account.UpdatedOnUtc = SYSUTCDATETIME()
        FROM dbo.AccountsChartAccounts account
        INNER JOIN (VALUES
            (1524, N'1162',             N'SA-Acct-1'),
            (1525, N'6718',             N'SA-Acct-1-1525'),
            (1590, NULL,                N'SA-Acct-1-1590'),
            (1595, N'91009',            N'SA-Acct-1-1595'),
            (1596, N'9648',             N'SA-Acct-1-1596'),
            (1597, N'M Hassan Bashir',  N'SA-Acct-1-1597'),
            (1598, N'7315',             N'SA-Acct-1-1598'),
            (5771, N'4783',             N'SA-Acct-1-5771'),
            (8809, NULL,                N'SA-Acct-1-8809')
        ) source(Id, BankAccountNumber, AccountReference)
            ON source.Id = account.Id
        WHERE account.TenantId = 3;
        """);

    // This repairs imported master data. Reverting it would break existing bank
    // statement links, so a destructive automatic Down migration is intentionally omitted.
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
