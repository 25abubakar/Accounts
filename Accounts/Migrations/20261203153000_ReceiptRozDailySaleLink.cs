using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203153000_ReceiptRozDailySaleLink")]
public sealed class ReceiptRozDailySaleLink : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            SET ANSI_NULLS ON;
            SET QUOTED_IDENTIFIER ON;
            IF COL_LENGTH(N'dbo.SaleRoznamchaDailySales', N'RoznamchaEntryId') IS NULL
                ALTER TABLE dbo.SaleRoznamchaDailySales ADD RoznamchaEntryId bigint NULL;
            """);

        migrationBuilder.Sql(
            """
            SET ANSI_NULLS ON;
            SET QUOTED_IDENTIFIER ON;
            IF NOT EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE name = N'IX_SaleRoznamchaDailySales_RoznamchaEntryId'
                  AND object_id = OBJECT_ID(N'dbo.SaleRoznamchaDailySales'))
                CREATE INDEX IX_SaleRoznamchaDailySales_RoznamchaEntryId
                    ON dbo.SaleRoznamchaDailySales (TenantId, RoznamchaEntryId)
                    WHERE RoznamchaEntryId IS NOT NULL;
            """);

        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_DailySaleCreate.sql");
    }
}