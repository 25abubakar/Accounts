using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110190000_FixPayrollWorkflowAndIncrementParity")]
public sealed class FixPayrollWorkflowAndIncrementParity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(FixPayrollWorkflowAndIncrementParity).Assembly.GetManifestResourceStream(
            "Accounts.Sql.StoredProcedures.usp_Payroll_GenerateMonthly.sql")!;
        using var reader = new StreamReader(stream);
        foreach (var batch in Regex.Split(
                     reader.ReadToEnd(),
                     @"^\s*GO\s*$",
                     RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch))
                migrationBuilder.Sql(batch);
        }

        // Correct already-saved Draft lines without rewriting approved payroll history.
        migrationBuilder.Sql("""
            UPDATE line
            SET line.ScaleIncrementCount = CONVERT(int, ROUND(
                CASE
                    WHEN line.CurrentPay > line.ScaleBasicSalary
                        THEN line.CurrentPay - line.ScaleBasicSalary
                    ELSE 0
                END,
                0))
            FROM dbo.PayrollLines line
            INNER JOIN dbo.PayrollRuns run ON run.Id = line.PayrollRunId
            WHERE run.Status = N'Draft';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Payroll workflow parity migration cannot be safely rolled back.");
}
