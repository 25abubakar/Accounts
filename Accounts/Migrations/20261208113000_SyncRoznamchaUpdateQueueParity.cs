using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261208113000_SyncRoznamchaUpdateQueueParity")]
public sealed class SyncRoznamchaUpdateQueueParity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF DB_ID(N'LTAccounts') IS NOT NULL
BEGIN
    UPDATE e
    SET
        e.IsClosed = ISNULL(L.isClosed, 0),
        e.EnterStatusId = L.EnterStatusId,
        e.IsDeleted = CASE WHEN L.isDeleted = 1 THEN 1 ELSE 0 END,
        e.IsSettled = ISNULL(L.isSettled, 0),
        e.IsManual = ISNULL(L.isManual, 0),
        e.UpdatedOnUtc = SYSUTCDATETIME(),
        e.UpdatedByUserId = N'migration:roznamcha-update-queue'
    FROM dbo.RoznamchaEntries e
    INNER JOIN LTAccounts.dbo.tblRoznamcha L
        ON L.Id = e.Id AND L.OrganizationId = 204
    WHERE e.TenantId = 3
      AND L.R_TypeId = 2
      AND L.CategoryId = 37
      AND L.isClosed = 1
      AND L.EnterStatusId <> 20;
END;
""");

        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Accounts_RoznamchaUpdate_List.sql");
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