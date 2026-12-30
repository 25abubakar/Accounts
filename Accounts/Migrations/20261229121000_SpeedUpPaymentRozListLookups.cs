using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261229121000_SpeedUpPaymentRozListLookups")]
public sealed class SpeedUpPaymentRozListLookups : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF NOT EXISTS (
                SELECT 1
                FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'dbo.tblDocumentsProcess')
                  AND name = N'IX_tblDocumentsProcess_EntryRef_Id')
            BEGIN
                CREATE NONCLUSTERED INDEX IX_tblDocumentsProcess_EntryRef_Id
                    ON dbo.tblDocumentsProcess (EntryRef, Id DESC)
                    INCLUDE (TenantId, Attachment, AttachmentPath);
            END
            """);

        migrationBuilder.Sql("""
            IF NOT EXISTS (
                SELECT 1
                FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'dbo.BankStatements')
                  AND name = N'IX_BankStatements_Tenant_MatchedRoz_Settled')
            BEGIN
                CREATE NONCLUSTERED INDEX IX_BankStatements_Tenant_MatchedRoz_Settled
                    ON dbo.BankStatements (TenantId, MatchedRoznamchaEntryId, IsSettled)
                    INCLUDE (ReferenceNumber, BankRef, TransactionReferenceNumber, InstrumentNo);
            END
            """);

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "Accounts.Sql.StoredProcedures.usp_Accounts_PaymentRoz_List.sql")
            ?? throw new InvalidOperationException("Missing embedded payment roz list procedure.");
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
