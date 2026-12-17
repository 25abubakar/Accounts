using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203160000_HardenPaymentRozInventoryLotFlow")]
public sealed class HardenPaymentRozInventoryLotFlow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            SET ANSI_NULLS ON;
            SET QUOTED_IDENTIFIER ON;
            IF COL_LENGTH(N'dbo.RoznamchaEntries', N'ProductId') IS NULL
                ALTER TABLE dbo.RoznamchaEntries ADD ProductId bigint NULL;
            """);

        migrationBuilder.Sql(
            """
            SET ANSI_NULLS ON;
            SET QUOTED_IDENTIFIER ON;
            IF NOT EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE name = N'IX_RoznamchaEntries_TenantId_ProductId'
                  AND object_id = OBJECT_ID(N'dbo.RoznamchaEntries'))
                CREATE INDEX IX_RoznamchaEntries_TenantId_ProductId
                    ON dbo.RoznamchaEntries (TenantId, ProductId);
            """);

        migrationBuilder.Sql(
            """
            SET ANSI_NULLS ON;
            SET QUOTED_IDENTIFIER ON;
            IF NOT EXISTS (
                SELECT 1 FROM sys.foreign_keys
                WHERE name = N'FK_RoznamchaEntries_SaleRoznamchaProducts_TenantId_ProductId')
                ALTER TABLE dbo.RoznamchaEntries WITH CHECK
                ADD CONSTRAINT FK_RoznamchaEntries_SaleRoznamchaProducts_TenantId_ProductId
                    FOREIGN KEY (TenantId, ProductId)
                    REFERENCES dbo.SaleRoznamchaProducts (TenantId, Id);
            """);

        migrationBuilder.Sql("""
            UPDATE entry
            SET entry.ProductId = receipt.ProductId
            FROM dbo.RoznamchaEntries entry
            INNER JOIN dbo.PaymentRoznamcha receipt
                ON receipt.TenantId = entry.TenantId
               AND receipt.RoznamchaEntryId = entry.Id
            WHERE entry.ProductId IS NULL;
            """);

        // Earlier popup completion incorrectly locked the Payment Roz row.
        // Only repair inventory-linked rows that are not settled; tenant data
        // and all accounting values remain untouched.
        migrationBuilder.Sql("""
            UPDATE entry
            SET entry.IsLocked = 0
            FROM dbo.RoznamchaEntries entry
            INNER JOIN dbo.PaymentRoznamcha receipt
                ON receipt.TenantId = entry.TenantId
               AND receipt.RoznamchaEntryId = entry.Id
            WHERE entry.IsLocked = 1
              AND entry.IsSettled = 0;
            """);

        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_InventoryStockAdd.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_RoznamchaEntries_SaleRoznamchaProducts_TenantId_ProductId",
            table: "RoznamchaEntries");
        migrationBuilder.DropIndex(
            name: "IX_RoznamchaEntries_TenantId_ProductId",
            table: "RoznamchaEntries");
        migrationBuilder.DropColumn(name: "ProductId", table: "RoznamchaEntries");
    }
}
