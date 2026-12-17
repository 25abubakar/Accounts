using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261215170000_MapSaleProductsToAllCompanyPlatforms")]
public sealed class MapSaleProductsToAllCompanyPlatforms : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.SaleRoznamchaPlatformProducts', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.SaleRoznamchaPlatformProducts
                (
                    TenantId int NOT NULL,
                    PlatformId int NOT NULL,
                    ProductId bigint NOT NULL,
                    CreatedOnUtc datetime2 NOT NULL
                        CONSTRAINT DF_SaleRoznamchaPlatformProducts_CreatedOnUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT PK_SaleRoznamchaPlatformProducts
                        PRIMARY KEY (TenantId, PlatformId, ProductId),
                    CONSTRAINT FK_SaleRoznamchaPlatformProducts_Platform
                        FOREIGN KEY (TenantId, PlatformId)
                        REFERENCES dbo.SaleRoznamchaPlatforms (TenantId, Id),
                    CONSTRAINT FK_SaleRoznamchaPlatformProducts_Product
                        FOREIGN KEY (TenantId, ProductId)
                        REFERENCES dbo.SaleRoznamchaProducts (TenantId, Id)
                );

                CREATE INDEX IX_SaleRoznamchaPlatformProducts_Product
                    ON dbo.SaleRoznamchaPlatformProducts (TenantId, ProductId, PlatformId);
            END;

            IF OBJECT_ID(N'dbo.SaleRoznamchaPlatformProductCategories', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.SaleRoznamchaPlatformProductCategories
                (
                    TenantId int NOT NULL,
                    PlatformId int NOT NULL,
                    ProductCategoryId int NOT NULL,
                    CreatedOnUtc datetime2 NOT NULL
                        CONSTRAINT DF_SaleRoznamchaPlatformProductCategories_CreatedOnUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT PK_SaleRoznamchaPlatformProductCategories
                        PRIMARY KEY (TenantId, PlatformId, ProductCategoryId),
                    CONSTRAINT FK_SaleRoznamchaPlatformProductCategories_Platform
                        FOREIGN KEY (TenantId, PlatformId)
                        REFERENCES dbo.SaleRoznamchaPlatforms (TenantId, Id),
                    CONSTRAINT FK_SaleRoznamchaPlatformProductCategories_Category
                        FOREIGN KEY (TenantId, ProductCategoryId)
                        REFERENCES dbo.SaleRoznamchaProductCategories (TenantId, Id)
                );

                CREATE INDEX IX_SaleRoznamchaPlatformProductCategories_Category
                    ON dbo.SaleRoznamchaPlatformProductCategories (TenantId, ProductCategoryId, PlatformId);
            END;

            INSERT INTO dbo.SaleRoznamchaPlatformProductCategories (TenantId, PlatformId, ProductCategoryId)
            SELECT category.TenantId, targetPlatform.Id, category.Id
            FROM dbo.SaleRoznamchaProductCategories category
            INNER JOIN dbo.SaleRoznamchaPlatforms targetPlatform
                ON targetPlatform.TenantId = category.TenantId
            WHERE NOT EXISTS
            (
                SELECT 1
                FROM dbo.SaleRoznamchaPlatformProductCategories existing
                WHERE existing.TenantId = category.TenantId
                  AND existing.PlatformId = targetPlatform.Id
                  AND existing.ProductCategoryId = category.Id
            );

            INSERT INTO dbo.SaleRoznamchaPlatformProducts (TenantId, PlatformId, ProductId)
            SELECT product.TenantId, targetPlatform.Id, product.Id
            FROM dbo.SaleRoznamchaProducts product
            INNER JOIN dbo.SaleRoznamchaPlatforms targetPlatform
                ON targetPlatform.TenantId = product.TenantId
            WHERE product.IsDeleted = 0
              AND NOT EXISTS
              (
                  SELECT 1
                  FROM dbo.SaleRoznamchaPlatformProducts existing
                  WHERE existing.TenantId = product.TenantId
                    AND existing.PlatformId = targetPlatform.Id
                    AND existing.ProductId = product.Id
              );
            """);

        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.MasterHierarchyProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.InventoryListProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.ProductMasterCreateProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.InventoryProductCreateProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.InventoryProductUpdateProcedure));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "SaleRoznamchaPlatformProducts");
        migrationBuilder.DropTable(name: "SaleRoznamchaPlatformProductCategories");
    }
}
