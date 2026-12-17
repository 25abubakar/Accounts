using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261216120000_ProductAwareInventoryLotNumbers")]
public sealed class ProductAwareInventoryLotNumbers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        MigrationStoredProcedures.DeployInlineDefinition(
            migrationBuilder,
            SaleRoznamchaSql.InventoryStockAddProcedure);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Data-safe rollback: the procedure remains compatible with existing lots.
    }
}
