using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

/// <summary>
/// Restores the original module boundary: accounting Payment/Receipt rows live
/// in RoznamchaEntries, while inventory lots live in SaleRoznamchaStockReceipts.
/// The rename preserves every existing inventory row and primary key.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261204150000_RestoreSaleRoznamchaInventoryTable")]
public sealed class RestoreSaleRoznamchaInventoryTable : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.SaleRoznamchaStockReceipts', N'U') IS NULL
               AND OBJECT_ID(N'dbo.PaymentRoznamcha', N'U') IS NOT NULL
            BEGIN
                EXEC sys.sp_rename
                    @objname = N'dbo.PaymentRoznamcha',
                    @newname = N'SaleRoznamchaStockReceipts',
                    @objtype = N'OBJECT';
            END;

            IF OBJECT_ID(N'dbo.SaleRoznamchaStockReceipts', N'U') IS NULL
                THROW 51000, 'Sale Roznamcha inventory table could not be restored.', 1;
            """);

        // Refresh every dependent object after the data-preserving rename.
        ApplyDefinition(migrationBuilder, SaleRoznamchaSql.PostInventoryPurchasePaymentProcedure);
        ApplyDefinition(migrationBuilder, SaleRoznamchaSql.InventoryStockAddProcedure);
        ApplyDefinition(migrationBuilder, SaleRoznamchaSql.InventoryListProcedure);
        ApplyDefinition(migrationBuilder, SaleRoznamchaSql.InventoryPurchaseDetailsView);
        ApplyDefinition(migrationBuilder, SaleRoznamchaSql.InventoryPurchaseListProcedure);
        ApplyDefinition(migrationBuilder, SaleRoznamchaSql.DailySaleCreateProcedure);
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Accounts_PaymentRoz_List.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Accounts_Roznamcha_List.sql");
    }

    private static void ApplySql(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource: {resourceName}");
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(
                     sql,
                     @"^\s*GO\s*$",
                     System.Text.RegularExpressions.RegexOptions.Multiline |
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            ApplyDefinition(migrationBuilder, batch);
        }
    }

    private static void ApplyDefinition(MigrationBuilder migrationBuilder, string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return;

        // SQL Server requires CREATE/ALTER PROCEDURE or VIEW to be the first
        // executable statement in its query batch. Some legacy definitions
        // include session SET statements before CREATE OR ALTER, so submit the
        // prefix and the object definition as separate migration commands.
        var createAt = sql.IndexOf("CREATE OR ALTER", StringComparison.OrdinalIgnoreCase);
        if (createAt > 0)
        {
            var prefix = sql[..createAt];
            if (!string.IsNullOrWhiteSpace(prefix)) migrationBuilder.Sql(prefix);
            sql = sql[createAt..];
        }

        if (!string.IsNullOrWhiteSpace(sql)) migrationBuilder.Sql(sql);
    }
}
