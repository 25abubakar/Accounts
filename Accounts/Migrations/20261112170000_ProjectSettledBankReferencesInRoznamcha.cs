using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

namespace Accounts.Migrations;

/// <summary>
/// Projects the matched bank statement reference and instrument on Payment/Receipt Roz grids
/// without overwriting the journal entry's original transaction fields.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261112170000_ProjectSettledBankReferencesInRoznamcha")]
public sealed class ProjectSettledBankReferencesInRoznamcha : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        const string resourceName = "Accounts.Sql.StoredProcedures.usp_Accounts_PaymentRoz_List.sql";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource: {resourceName}");
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(sql, @"^\s*GO\s*$",
                     System.Text.RegularExpressions.RegexOptions.Multiline |
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            if (!string.IsNullOrWhiteSpace(batch)) migrationBuilder.Sql(batch);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
