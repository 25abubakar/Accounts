using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261204170000_LibraryDocumentsPaymentDescriptionColumn")]
public sealed class LibraryDocumentsPaymentDescriptionColumn : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Library_Documents_List.sql");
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
}