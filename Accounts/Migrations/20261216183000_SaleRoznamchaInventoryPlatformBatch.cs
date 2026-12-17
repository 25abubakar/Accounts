using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261216183000_SaleRoznamchaInventoryPlatformBatch")]
public sealed class SaleRoznamchaInventoryPlatformBatch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.SaleRoznamchaInventoryPlatformBatches', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.SaleRoznamchaInventoryPlatformBatches
                (
                    Id bigint IDENTITY(1, 1) NOT NULL PRIMARY KEY,
                    TenantId int NOT NULL,
                    RoznamchaEntryId bigint NOT NULL,
                    PlatformId int NOT NULL,
                    ProductCategoryId int NOT NULL,
                    LotNumber nvarchar(50) NULL,
                    Reference nvarchar(100) NULL,
                    ProductCount int NOT NULL,
                    TotalQuantity decimal(18, 4) NOT NULL,
                    TotalPurchaseCost decimal(18, 2) NOT NULL,
                    CurrencyId int NOT NULL,
                    FromAccountId int NOT NULL,
                    PurchasedDate date NOT NULL,
                    Description nvarchar(1000) NULL,
                    CreatedByUserId nvarchar(450) NULL,
                    CreatedOnUtc datetime2 NOT NULL CONSTRAINT DF_SaleRozInvPlatformBatch_Created DEFAULT SYSUTCDATETIME()
                );
                CREATE INDEX IX_SaleRozInvPlatformBatch_TenantPayment
                    ON dbo.SaleRoznamchaInventoryPlatformBatches (TenantId, RoznamchaEntryId, PlatformId);
            END;

            IF COL_LENGTH(N'dbo.SaleRoznamchaStockReceipts', N'PlatformBatchId') IS NULL
                ALTER TABLE dbo.SaleRoznamchaStockReceipts ADD PlatformBatchId bigint NULL;
            """);

        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_InventoryStockAdd.sql");
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_InventoryPurchaseList.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF COL_LENGTH(N'dbo.SaleRoznamchaStockReceipts', N'PlatformBatchId') IS NOT NULL
                ALTER TABLE dbo.SaleRoznamchaStockReceipts DROP COLUMN PlatformBatchId;
            DROP TABLE IF EXISTS dbo.SaleRoznamchaInventoryPlatformBatches;
            """);
    }
}