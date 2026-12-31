using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261231091000_AlignPayAllowancesWithLegacyLogics")]
public sealed class AlignPayAllowancesWithLegacyLogics : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        DeployResource(migrationBuilder, "Accounts.Sql.StoredProcedures.fn_Payroll_ScaleProjection.sql");
        DeployResource(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_GenerateMonthly.sql");
        DeployResource(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_RecalculateRunTotals.sql");
        DeployResource(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Pay_BonusGenerate_Candidates.sql");
        DeployResource(migrationBuilder, "Accounts.Sql.StoredProcedures.Wave1_PayAttendance_ListProcedures.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }

    private static void DeployResource(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(AlignPayAllowancesWithLegacyLogics).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource: {resourceName}");
        using var reader = new StreamReader(stream);
        var body = reader.ReadToEnd();
        foreach (var batch in Regex.Split(body, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(batch))
                continue;
            var createAt = Regex.Match(batch, @"(?im)^\s*CREATE\s+OR\s+ALTER\s+");
            if (!createAt.Success)
            {
                migrationBuilder.Sql(batch);
                continue;
            }
            if (createAt.Index > 0)
            {
                var prefix = batch[..createAt.Index].Trim();
                if (!string.IsNullOrWhiteSpace(prefix))
                    migrationBuilder.Sql(prefix);
            }
            migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(batch[createAt.Index..].Trim()));
        }
    }
}
