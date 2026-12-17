using System.IO;
using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261209153001_BillingPaymentLegacyApptParity")]
public sealed class BillingPaymentLegacyApptParity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ApplyEmbeddedSql(migrationBuilder, "Accounts.Sql.Views.BillingLegacyCompatibilityViews.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_Claims_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ClaimCodeDetails_List.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Forward-only parity fix; prior definitions remain in source control history.
    }

    private static void ApplyEmbeddedSql(MigrationBuilder migrationBuilder, string resourceName)
    {
        var assembly = typeof(ApplicationDbContext).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource {resourceName}.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    private static void ApplyEmbeddedProcedure(MigrationBuilder migrationBuilder, string resourceName) =>
        ApplyEmbeddedSql(migrationBuilder, resourceName);
}