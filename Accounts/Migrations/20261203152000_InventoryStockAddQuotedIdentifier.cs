using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203152000_InventoryStockAddQuotedIdentifier")]
public sealed class InventoryStockAddQuotedIdentifier : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_InventoryStockAdd.sql");
}