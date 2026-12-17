using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[Migration("20261203140000_PaymentRozInventoryLotNumber")]
public sealed class PaymentRozInventoryLotNumber : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "LotNumber",
            table: "RoznamchaEntries",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "StockReceiptId",
            table: "RoznamchaEntries",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LotNumber",
            table: "PaymentRoznamcha",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "LotNumber", table: "PaymentRoznamcha");
        migrationBuilder.DropColumn(name: "StockReceiptId", table: "RoznamchaEntries");
        migrationBuilder.DropColumn(name: "LotNumber", table: "RoznamchaEntries");
    }
}