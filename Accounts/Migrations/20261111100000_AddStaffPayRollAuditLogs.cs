using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261111100000_AddStaffPayRollAuditLogs")]
public sealed class AddStaffPayRollAuditLogs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'dbo.tblStaffPayRollLogs', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.tblStaffPayRollLogs
                (
                    Id bigint IDENTITY(1,1) NOT NULL
                        CONSTRAINT PK_tblStaffPayRollLogs PRIMARY KEY,
                    TenantId int NOT NULL,
                    StaffPayRollId int NULL,
                    PayrollRunId bigint NULL,
                    PayrollLineId bigint NULL,
                    LTNO nvarchar(50) NULL,
                    SalMonth int NULL,
                    Year int NULL,
                    Action nvarchar(50) NOT NULL,
                    ChangedFields nvarchar(1000) NULL,
                    OldValuesJson nvarchar(max) NULL,
                    NewValuesJson nvarchar(max) NULL,
                    Reason nvarchar(1000) NULL,
                    ChangedByUserId nvarchar(450) NULL,
                    ChangedByName nvarchar(150) NULL,
                    ChangedOnUtc datetime2 NOT NULL
                        CONSTRAINT DF_tblStaffPayRollLogs_ChangedOnUtc DEFAULT SYSUTCDATETIME(),
                    CONSTRAINT FK_tblStaffPayRollLogs_Tenants_TenantId
                        FOREIGN KEY (TenantId) REFERENCES dbo.Tenants(Id),
                    CONSTRAINT FK_tblStaffPayRollLogs_PayrollRuns_PayrollRunId
                        FOREIGN KEY (PayrollRunId) REFERENCES dbo.PayrollRuns(Id) ON DELETE SET NULL
                );

                CREATE INDEX IX_tblStaffPayRollLogs_TenantId_PayrollRunId_ChangedOnUtc
                    ON dbo.tblStaffPayRollLogs(TenantId, PayrollRunId, ChangedOnUtc DESC);
                CREATE INDEX IX_tblStaffPayRollLogs_TenantId_StaffPayRollId_ChangedOnUtc
                    ON dbo.tblStaffPayRollLogs(TenantId, StaffPayRollId, ChangedOnUtc DESC);
            END
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS dbo.tblStaffPayRollLogs;");
}
