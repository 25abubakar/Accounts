using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261230103500_OptimizeBillingReceiptRozListLoad")]
public sealed class OptimizeBillingReceiptRozListLoad : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ApplyEmbeddedSql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ReceiptRoz_List.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }

    private static void ApplyEmbeddedSql(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource {resourceName}.");
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(
                     sql, @"^\s*GO\s*$",
                     System.Text.RegularExpressions.RegexOptions.Multiline |
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch)) migrationBuilder.Sql(batch);
        }
    }
}
