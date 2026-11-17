using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110240000_PayrollLegacySyncIdentityInsert")]
public sealed class PayrollLegacySyncIdentityInsert : Migration
{
    private static void DeployProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(PayrollLegacySyncIdentityInsert).Assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        foreach (var batch in Regex.Split(
                     reader.ReadToEnd(),
                     @"^\s*GO\s*$",
                     RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch))
                migrationBuilder.Sql(batch);
        }
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        DeployProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_SyncLegacyStaffPayRoll.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Payroll legacy sync identity migration cannot be safely rolled back.");
}
