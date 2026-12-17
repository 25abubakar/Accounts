using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261214193000_FixCustomerLedgerVisibilityIsShow")]
public sealed class FixCustomerLedgerVisibilityIsShow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Accounts_CustomerLedger_List.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}