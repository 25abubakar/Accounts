using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261230162000_ApplyCopayManualSettleStatus")]
public sealed class ApplyCopayManualSettleStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DECLARE @statusId int =
                (SELECT TOP (1) Id FROM PlatformSettings.Statuses WHERE Name = N'M Settle' ORDER BY Id);
            IF @statusId IS NULL
                THROW 51000, 'M Settle status is missing.', 1;

            UPDATE dbo.CopayStatements
            SET StatusId = @statusId
            WHERE IsSettled = 1
              AND IsManual = 1
              AND StatusId IN (20, 1066, 1081, 1082, 1083, 1087);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
