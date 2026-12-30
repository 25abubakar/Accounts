using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261230161000_MapRozManualSettleStatusToCopay")]
public sealed class MapRozManualSettleStatusToCopay : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DECLARE @statusId int =
                (SELECT TOP (1) Id FROM PlatformSettings.Statuses WHERE Name = N'M Settle' ORDER BY Id);
            DECLARE @colorId int =
                (SELECT TOP (1) Id FROM PlatformSettings.Colors WHERE ColorCode = N'#05F8F3' ORDER BY Id);

            IF @statusId IS NULL OR @colorId IS NULL
                THROW 51000, 'M Settle status or #05F8F3 color is missing.', 1;

            INSERT PlatformSettings.ProcessStatuses(ProcessId, StatusId, ColorId, CreatedOnUtc)
            SELECT p.Id, @statusId, @colorId, SYSUTCDATETIME()
            FROM PlatformSettings.Processes p
            WHERE p.Name IN (N'Copay', N'Payment', N'Receipt')
              AND NOT EXISTS (
                  SELECT 1
                  FROM PlatformSettings.ProcessStatuses existing
                  WHERE existing.ProcessId = p.Id AND existing.StatusId = @statusId);

            UPDATE PlatformSettings.ProcessStatuses
            SET ColorId = @colorId
            WHERE StatusId = @statusId;

            UPDATE dbo.CopayStatements
            SET StatusId = @statusId
            WHERE IsSettled = 1
              AND IsManual = 1
              AND StatusId IN (20, 1066, 1082);

            UPDATE dbo.RoznamchaEntries
            SET EnterStatusId = @statusId
            WHERE IsDeleted = 0
              AND IsSettled = 1
              AND IsManual = 1
              AND EnterStatusId IN (20, 1066);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
