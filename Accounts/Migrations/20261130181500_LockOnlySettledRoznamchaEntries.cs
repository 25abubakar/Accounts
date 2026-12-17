using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261130181500_LockOnlySettledRoznamchaEntries")]
public sealed class LockOnlySettledRoznamchaEntries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            SET ANSI_NULLS ON;
            SET QUOTED_IDENTIFIER ON;
            SET ANSI_PADDING ON;
            SET ANSI_WARNINGS ON;
            SET ARITHABORT ON;
            SET CONCAT_NULL_YIELDS_NULL ON;
            SET NUMERIC_ROUNDABORT OFF;

            DECLARE @ApprovedStatusId int = (
                SELECT TOP (1) Id
                FROM PlatformSettings.Statuses
                WHERE IsActive = 1 AND UPPER(Name) IN (N'APPROVED', N'APPROVE')
                ORDER BY CASE WHEN UPPER(Name) = N'APPROVED' THEN 0 ELSE 1 END, Id);

            -- Approved is an intermediate workflow state and must remain editable.
            UPDATE dbo.RoznamchaEntries
            SET IsLocked = 0
            WHERE IsDeleted = 0
              AND IsSettled = 0
              AND (IsApproved = 1 OR EnterStatusId = @ApprovedStatusId);

            -- A completed settlement is the point at which the entry becomes locked.
            UPDATE dbo.RoznamchaEntries
            SET IsLocked = 1
            WHERE IsDeleted = 0
              AND IsSettled = 1;
            """);
    }
}
