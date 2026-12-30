using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261230155000_AddRozManualSettleStatus")]
public sealed class AddRozManualSettleStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF NOT EXISTS (
                SELECT 1 FROM PlatformSettings.Statuses WITH (UPDLOCK, HOLDLOCK)
                WHERE Name = N'M Settle')
            BEGIN
                INSERT PlatformSettings.Statuses(Name, IsActive, CreatedOnUtc)
                VALUES(N'M Settle', 1, SYSUTCDATETIME());
            END;

            DECLARE @statusId int =
                (SELECT TOP (1) Id FROM PlatformSettings.Statuses WHERE Name = N'M Settle' ORDER BY Id);

            DECLARE @colorId int =
                (SELECT TOP (1) Id FROM PlatformSettings.Colors WHERE ColorCode = N'#05F8F3' ORDER BY Id);
            IF @colorId IS NULL
                THROW 51000, 'The configured manual settle color #05F8F3 is missing.', 1;

            INSERT PlatformSettings.ProcessStatuses(ProcessId, StatusId, ColorId, CreatedOnUtc)
            SELECT p.Id, @statusId, @colorId, SYSUTCDATETIME()
            FROM PlatformSettings.Processes p
            WHERE p.Name IN (N'Payment', N'Receipt')
              AND NOT EXISTS (
                  SELECT 1
                  FROM PlatformSettings.ProcessStatuses existing
                  WHERE existing.ProcessId = p.Id AND existing.StatusId = @statusId);

            UPDATE dbo.RoznamchaEntries
            SET EnterStatusId = @statusId
            WHERE IsDeleted = 0
              AND IsSettled = 1
              AND IsManual = 1
              AND RoznamchaTypeId IN (1, 2)
              AND EnterStatusId IN (20, 1066);
            """);

        ApplyEmbeddedSql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Accounts_PaymentRoz_List.sql");
        ApplyEmbeddedSql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ReceiptRoz_List.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }

    private static void ApplyEmbeddedSql(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource {resourceName}.");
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
