using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110220000_RestoreOctober2026LegacyStaffPayRoll")]
public sealed class RestoreOctober2026LegacyStaffPayRoll : Migration
{
    private static void DeploySql(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(RestoreOctober2026LegacyStaffPayRoll).Assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    private static void DeployProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(RestoreOctober2026LegacyStaffPayRoll).Assembly.GetManifestResourceStream(resourceName)!;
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
        DeployProcedure(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Payroll_SyncLegacyStaffPayRoll.sql");

        DeploySql(
            migrationBuilder,
            "Accounts.Migrations.Sql.20261110220000_RestoreOctober2026_tblStaffPayRoll.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("October 2026 legacy tblStaffPayRoll restore cannot be safely rolled back.");
}
