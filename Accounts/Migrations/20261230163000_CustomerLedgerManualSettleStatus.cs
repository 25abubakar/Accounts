using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261230163000_CustomerLedgerManualSettleStatus")]
public sealed class CustomerLedgerManualSettleStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
