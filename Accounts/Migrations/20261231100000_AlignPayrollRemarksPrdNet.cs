using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261231100000_AlignPayrollRemarksPrdNet")]
public sealed class AlignPayrollRemarksPrdNet : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        DeployResource(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_GenerateMonthly.sql");
        DeployResource(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_RecalculateRunTotals.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }

    private static void DeployResource(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(AlignPayrollRemarksPrdNet).Assembly.GetManifestResourceStream(resourceName)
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
