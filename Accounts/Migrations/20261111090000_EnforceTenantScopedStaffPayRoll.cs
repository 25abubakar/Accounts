using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261111090000_EnforceTenantScopedStaffPayRoll")]
public sealed class EnforceTenantScopedStaffPayRoll : Migration
{
    private static void DeployProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(EnforceTenantScopedStaffPayRoll).Assembly.GetManifestResourceStream(resourceName)!;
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
        // Repair databases where the earlier compatibility migration assigned a fixed tenant.
        // Only an unambiguous employee/month mapping is allowed to change ownership.
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.tblStaffPayRoll', N'TenantId') IS NULL
                ALTER TABLE dbo.tblStaffPayRoll ADD TenantId int NULL;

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
            WHERE r.TenantId IS NULL OR r.TenantId = 0 OR r.TenantId <> u.TenantId;

            IF EXISTS (SELECT 1 FROM dbo.tblStaffPayRoll WHERE TenantId IS NULL OR TenantId = 0)
                THROW 51030,
                    'Unable to determine TenantId for one or more tblStaffPayRoll rows. Map LTNO/Pid to a tenant before applying this migration.',
                    1;

            DECLARE @DefaultConstraint sysname;
            SELECT @DefaultConstraint = dc.name
            FROM sys.default_constraints dc
            INNER JOIN sys.columns c
                ON c.object_id = dc.parent_object_id
               AND c.column_id = dc.parent_column_id
            WHERE dc.parent_object_id = OBJECT_ID(N'dbo.tblStaffPayRoll')
              AND c.name = N'TenantId';

            IF @DefaultConstraint IS NOT NULL
            BEGIN
                DECLARE @DropDefaultSql nvarchar(max) =
                    N'ALTER TABLE dbo.tblStaffPayRoll DROP CONSTRAINT ' + QUOTENAME(@DefaultConstraint) + N';';
                EXEC sys.sp_executesql @DropDefaultSql;
            END

            ALTER TABLE dbo.tblStaffPayRoll ALTER COLUMN TenantId int NOT NULL;

            IF NOT EXISTS (
                SELECT 1 FROM sys.foreign_keys
                WHERE parent_object_id = OBJECT_ID(N'dbo.tblStaffPayRoll')
                  AND name = N'FK_tblStaffPayRoll_Tenants_TenantId')
            BEGIN
                ALTER TABLE dbo.tblStaffPayRoll WITH CHECK
                    ADD CONSTRAINT FK_tblStaffPayRoll_Tenants_TenantId
                    FOREIGN KEY (TenantId) REFERENCES dbo.Tenants(Id);
                ALTER TABLE dbo.tblStaffPayRoll
                    CHECK CONSTRAINT FK_tblStaffPayRoll_Tenants_TenantId;
            END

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
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Tenant-scoped payroll ownership cannot be safely rolled back.");
}
