using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110160000_BillingServicesRuntimeContractFixes")]
public sealed class BillingServicesRuntimeContractFixes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ArReport_List.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_MicsReport_List.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CodeUsage_List.sql");

        migrationBuilder.Sql("""
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.tblClaimCodeAmountDetails') AND name = N'IX_ClaimAmount_ClosedList')
    CREATE INDEX IX_ClaimAmount_ClosedList
        ON dbo.tblClaimCodeAmountDetails(TenantId, IsReProcess, IsClosed, ApptCodeId, Id DESC)
        INCLUDE(EobStatusId, LoadDate, PaidAmount, PatientResponsibility, EobCheckNo, Remark);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.tblClaimCodeStatusLog') AND name = N'IX_ClaimStatusLog_ClosedList')
    CREATE INDEX IX_ClaimStatusLog_ClosedList
        ON dbo.tblClaimCodeStatusLog(TenantId, CodeAmtId, CodeId, CreatedDate DESC, Id DESC)
        INCLUDE(Remind_Date);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.tblClaimGrpCodeDetails') AND name = N'IX_ClaimGroupCode_ClosedList')
    CREATE INDEX IX_ClaimGroupCode_ClosedList
        ON dbo.tblClaimGrpCodeDetails(TenantId, AppCodeId, CodeAmtId)
        INCLUDE(Grp_Code, Grp_Amt);
""");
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

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
DROP INDEX IF EXISTS IX_ClaimAmount_ClosedList ON dbo.tblClaimCodeAmountDetails;
DROP INDEX IF EXISTS IX_ClaimStatusLog_ClosedList ON dbo.tblClaimCodeStatusLog;
DROP INDEX IF EXISTS IX_ClaimGroupCode_ClosedList ON dbo.tblClaimGrpCodeDetails;
""");
    }
}
