using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110120000_BillingServicesChildParity")]
public sealed class BillingServicesChildParity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ApplySql(migrationBuilder, "Accounts.Sql.Views.BillingLegacyCompatibilityViews.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ReProcess_List.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CptsProcessed_List.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ArReport_List.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CallList_List.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ClosedList_List.sql");
    }

    private static void ApplySql(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource: {resourceName}");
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

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
