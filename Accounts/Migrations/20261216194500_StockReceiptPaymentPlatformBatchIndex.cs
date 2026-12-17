using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261216194500_StockReceiptPaymentPlatformBatchIndex")]
public sealed class StockReceiptPaymentPlatformBatchIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF EXISTS (
                SELECT 1
                FROM sys.indexes
                WHERE name = N'IX_SaleRoznamchaStockReceipts_RoznamchaEntryId'
                  AND object_id = OBJECT_ID(N'dbo.SaleRoznamchaStockReceipts'))
            BEGIN
                DROP INDEX [IX_SaleRoznamchaStockReceipts_RoznamchaEntryId]
                    ON [dbo].[SaleRoznamchaStockReceipts];
            END;

            CREATE UNIQUE INDEX [IX_SaleRoznamchaStockReceipts_RoznamchaEntryId]
                ON [dbo].[SaleRoznamchaStockReceipts] ([RoznamchaEntryId])
                WHERE [RoznamchaEntryId] IS NOT NULL AND [PlatformBatchId] IS NULL;
            """);

        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_InventoryStockAdd.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF EXISTS (
                SELECT 1
                FROM sys.indexes
                WHERE name = N'IX_SaleRoznamchaStockReceipts_RoznamchaEntryId'
                  AND object_id = OBJECT_ID(N'dbo.SaleRoznamchaStockReceipts'))
            BEGIN
                DROP INDEX [IX_SaleRoznamchaStockReceipts_RoznamchaEntryId]
                    ON [dbo].[SaleRoznamchaStockReceipts];
            END;

            CREATE UNIQUE INDEX [IX_SaleRoznamchaStockReceipts_RoznamchaEntryId]
                ON [dbo].[SaleRoznamchaStockReceipts] ([RoznamchaEntryId])
                WHERE [RoznamchaEntryId] IS NOT NULL;
            """);
    }
}