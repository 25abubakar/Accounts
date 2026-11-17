using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110230000_PayrollAuthoritativeStaffPayRoll")]
public sealed class PayrollAuthoritativeStaffPayRoll : Migration
{
    private static void DeployProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(PayrollAuthoritativeStaffPayRoll).Assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        foreach (var batch in Regex.Split(
                     reader.ReadToEnd(),
                     @"^\s*GO\s*$",
                     RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch))
                migrationBuilder.Sql(batch);
        }
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.tblStaffPayRoll', N'TenantId') IS NULL
            BEGIN
                ALTER TABLE dbo.tblStaffPayRoll ADD TenantId int NULL;
            END
            """);

        migrationBuilder.Sql("""
            ;WITH TenantCandidates AS
            (
                SELECT r.Id, pr.TenantId
                FROM dbo.tblStaffPayRoll r
                INNER JOIN dbo.PayrollLines pl
                    ON pl.EmployeeNumber = r.LTNO
                   AND pl.Month = r.SalMonth
                   AND pl.Year = r.Year
                INNER JOIN dbo.PayrollRuns pr
                    ON pr.Id = pl.PayrollRunId
                   AND pr.TenantId = pl.TenantId

                UNION

                SELECT r.Id, p.TenantId
                FROM dbo.tblStaffPayRoll r
                INNER JOIN dbo.Persons p ON p.LegacyPersonId = r.Pid

                UNION

                SELECT r.Id, sv.TenantId
                FROM dbo.tblStaffPayRoll r
                INNER JOIN dbo.StaffVacancy sv ON sv.LoginId = r.LTNO
            ), UnambiguousTenant AS
            (
                SELECT Id, MIN(TenantId) AS TenantId
                FROM TenantCandidates
                GROUP BY Id
                HAVING MIN(TenantId) = MAX(TenantId)
            )
            UPDATE r
               SET TenantId = u.TenantId
            FROM dbo.tblStaffPayRoll r
            INNER JOIN UnambiguousTenant u ON u.Id = r.Id
            WHERE r.TenantId IS NULL OR r.TenantId = 0;

            IF EXISTS (SELECT 1 FROM dbo.tblStaffPayRoll WHERE TenantId IS NULL OR TenantId = 0)
                THROW 51030,
                    'Unable to determine TenantId for one or more tblStaffPayRoll rows. Map LTNO/Pid to a tenant before applying this migration.',
                    1;

            ALTER TABLE dbo.tblStaffPayRoll ALTER COLUMN TenantId int NOT NULL;

            IF NOT EXISTS (
                SELECT 1
                FROM sys.foreign_keys
                WHERE parent_object_id = OBJECT_ID(N'dbo.tblStaffPayRoll')
                  AND name = N'FK_tblStaffPayRoll_Tenants_TenantId')
            BEGIN
                ALTER TABLE dbo.tblStaffPayRoll WITH CHECK
                    ADD CONSTRAINT FK_tblStaffPayRoll_Tenants_TenantId
                    FOREIGN KEY (TenantId) REFERENCES dbo.Tenants(Id);
                ALTER TABLE dbo.tblStaffPayRoll
                    CHECK CONSTRAINT FK_tblStaffPayRoll_Tenants_TenantId;
            END
            """);

        migrationBuilder.Sql("""
            IF EXISTS (
                SELECT 1 FROM sys.columns
                WHERE object_id = OBJECT_ID(N'dbo.tblStaffPayRoll')
                  AND name = N'LTNO'
                  AND max_length = -1)
            BEGIN
                ALTER TABLE dbo.tblStaffPayRoll ALTER COLUMN LTNO nvarchar(50) NULL;
            END
            """);

        migrationBuilder.Sql("""
            IF NOT EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE name = N'IX_tblStaffPayRoll_TenantId_SalMonth_Year_LTNO'
                  AND object_id = OBJECT_ID(N'dbo.tblStaffPayRoll'))
            BEGIN
                CREATE UNIQUE INDEX IX_tblStaffPayRoll_TenantId_SalMonth_Year_LTNO
                    ON dbo.tblStaffPayRoll (TenantId, SalMonth, Year, LTNO)
                    WHERE LTNO IS NOT NULL;
            END
            """);

        DeployProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_SyncLegacyStaffPayRoll.sql");
        DeployProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_MirrorStaffPayRollToLines.sql");
        DeployProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Payroll_GenerateMonthly.sql");

        migrationBuilder.Sql("""
            DECLARE @RunId BIGINT;
            DECLARE @TenantId INT;
            DECLARE run_cursor CURSOR LOCAL FAST_FORWARD FOR
                SELECT pr.Id, pr.TenantId
                FROM dbo.PayrollRuns pr
                ORDER BY pr.Id;
            OPEN run_cursor;
            FETCH NEXT FROM run_cursor INTO @RunId, @TenantId;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                EXEC dbo.usp_Payroll_SyncLegacyStaffPayRoll @TenantId = @TenantId, @PayrollRunId = @RunId;
                EXEC dbo.usp_Payroll_MirrorStaffPayRollToLines @TenantId = @TenantId, @PayrollRunId = @RunId;
                FETCH NEXT FROM run_cursor INTO @RunId, @TenantId;
            END
            CLOSE run_cursor;
            DEALLOCATE run_cursor;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Payroll authoritative tblStaffPayRoll migration cannot be safely rolled back.");
}
