using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203150000_InventoryEMarketingPurchaseList")]
public sealed class InventoryEMarketingPurchaseList : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(SaleRoznamchaSql.InventoryPurchaseDetailsView);
        migrationBuilder.Sql(SaleRoznamchaSql.InventoryPurchaseListProcedure);
    }
}