using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261109130000_BillingServicesLegacyParity")]
public sealed class BillingServicesLegacyParity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH('dbo.tblClaimCodeAmountDetails', 'WProcessDate') IS NULL
    ALTER TABLE dbo.tblClaimCodeAmountDetails ADD WProcessDate datetime2 NULL;

IF OBJECT_ID('dbo.tblClaimCodeStatusLog', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblClaimCodeStatusLog (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblClaimCodeStatusLog PRIMARY KEY,
        TenantId int NULL,
        CodeId int NULL,
        CodeAmtId int NULL,
        StatusId int NULL,
        Remarks nvarchar(1000) NULL,
        Remind_Date datetime2 NULL,
        CreatedBy nvarchar(450) NULL,
        CreatedDate datetime2 NULL CONSTRAINT DF_tblClaimCodeStatusLog_CreatedDate DEFAULT (GETUTCDATE())
    );
    CREATE INDEX IX_tblClaimCodeStatusLog_Code ON dbo.tblClaimCodeStatusLog(TenantId, CodeId, CodeAmtId) INCLUDE(StatusId, CreatedDate, Remind_Date);
END
ELSE IF COL_LENGTH('dbo.tblClaimCodeStatusLog', 'TenantId') IS NULL
    ALTER TABLE dbo.tblClaimCodeStatusLog ADD TenantId int NULL;

IF OBJECT_ID('dbo.tblProcessCode', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblProcessCode (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblProcessCode PRIMARY KEY,
        ProcessId int NULL,
        Code_Val nvarchar(50) NULL,
        Description nvarchar(200) NULL,
        isActive bit NULL CONSTRAINT DF_tblProcessCode_isActive DEFAULT (1)
    );
    CREATE INDEX IX_tblProcessCode_Process ON dbo.tblProcessCode(ProcessId, Code_Val) WHERE isActive = 1;
END;

IF OBJECT_ID('dbo.tblBillingARRules', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblBillingARRules (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblBillingARRules PRIMARY KEY,
        NoOfDay int NULL,
        StatusId int NULL,
        isActive bit NULL CONSTRAINT DF_tblBillingARRules_isActive DEFAULT (1)
    );
END;
""");

        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.Views.BillingLegacyCompatibilityViews.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ReProcess_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CptsProcessed_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ArReport_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CallList_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ClosedList_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_MicsReport_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ClaimMasterList_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CodeUsage_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CodeStatusLog_List.sql");
        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_PatientMaster_List.sql");
    }

    private static void ApplyEmbeddedProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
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
