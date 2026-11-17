using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261111120000_UnifyPayrollProficiencyAssessment")]
public sealed class UnifyPayrollProficiencyAssessment : Migration
{
    private static void DeployProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(UnifyPayrollProficiencyAssessment).Assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        foreach (var batch in Regex.Split(reader.ReadToEnd(), @"^\s*GO\s*$",
                     RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch)) migrationBuilder.Sql(batch);
        }
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        DeployProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_SyncLegacyStaffPayRoll.sql");
        DeployProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_MirrorStaffPayRollToLines.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Payroll proficiency/assessment consolidation cannot be safely rolled back.");
}
