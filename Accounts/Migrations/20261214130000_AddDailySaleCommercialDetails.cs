using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261214130000_AddDailySaleCommercialDetails")]
public sealed class AddDailySaleCommercialDetails : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'TaxAmount') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD TaxAmount decimal(18,2) NOT NULL CONSTRAINT DF_SaleRoznamchaInvoices_TaxAmount DEFAULT (0);
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'FeeAmount') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD FeeAmount decimal(18,2) NOT NULL CONSTRAINT DF_SaleRoznamchaInvoices_FeeAmount DEFAULT (0);
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'DiscountAmount') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD DiscountAmount decimal(18,2) NOT NULL CONSTRAINT DF_SaleRoznamchaInvoices_DiscountAmount DEFAULT (0);
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'ShippingAmount') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD ShippingAmount decimal(18,2) NOT NULL CONSTRAINT DF_SaleRoznamchaInvoices_ShippingAmount DEFAULT (0);
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'ChargesAmount') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD ChargesAmount decimal(18,2) NOT NULL CONSTRAINT DF_SaleRoznamchaInvoices_ChargesAmount DEFAULT (0);
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'Location') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD Location nvarchar(200) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'LocationFrom') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD LocationFrom nvarchar(200) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'PaymentId') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD PaymentId nvarchar(100) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerName') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerName nvarchar(200) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerTelephone') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerTelephone nvarchar(50) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerEmail') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerEmail nvarchar(254) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerAddress') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerAddress nvarchar(500) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerCity') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerCity nvarchar(100) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerState') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerState nvarchar(100) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerZip') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerZip nvarchar(30) NULL;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerCountry') IS NULL
                ALTER TABLE dbo.SaleRoznamchaInvoices ADD BuyerCountry nvarchar(100) NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerCountry') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerCountry;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerZip') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerZip;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerState') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerState;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerCity') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerCity;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerAddress') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerAddress;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerEmail') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerEmail;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerTelephone') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerTelephone;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'BuyerName') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN BuyerName;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'PaymentId') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN PaymentId;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'LocationFrom') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN LocationFrom;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'Location') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN Location;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'ChargesAmount') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN ChargesAmount;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'ShippingAmount') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN ShippingAmount;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'DiscountAmount') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN DiscountAmount;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'FeeAmount') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN FeeAmount;
            IF COL_LENGTH(N'dbo.SaleRoznamchaInvoices', N'TaxAmount') IS NOT NULL ALTER TABLE dbo.SaleRoznamchaInvoices DROP COLUMN TaxAmount;
            """);
    }
}
