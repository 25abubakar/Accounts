using Accounts.Data;
using Accounts.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261214200000_AddSaleRoznamchaLocations")]
public sealed class AddSaleRoznamchaLocations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.SaleRoznamchaLocations', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.SaleRoznamchaLocations (
                    Id int NOT NULL IDENTITY(1, 1),
                    TenantId int NOT NULL,
                    Code nvarchar(30) NOT NULL,
                    Name nvarchar(100) NOT NULL,
                    SortOrder int NOT NULL CONSTRAINT DF_SaleRoznamchaLocations_SortOrder DEFAULT (0),
                    IsActive bit NOT NULL CONSTRAINT DF_SaleRoznamchaLocations_IsActive DEFAULT (1),
                    CONSTRAINT PK_SaleRoznamchaLocations PRIMARY KEY (Id),
                    CONSTRAINT FK_SaleRoznamchaLocations_Tenants FOREIGN KEY (TenantId)
                        REFERENCES dbo.Tenants (Id) ON DELETE NO ACTION
                );
                CREATE UNIQUE INDEX UX_SaleRoznamchaLocations_Tenant_Code
                    ON dbo.SaleRoznamchaLocations (TenantId, Code);
            END;
            """);

        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsListWithColorsProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsSaveWithColorsProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsDeactivateProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsListProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsSaveProcedure));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "SaleRoznamchaLocations");
    }
}