using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261125120000_SyncReceiptRozStatusColorsFromLegacy")]
public sealed class SyncReceiptRozStatusColorsFromLegacy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DECLARE @PaymentProcessId INT = (SELECT Id FROM PlatformSettings.Processes WHERE Name = N'Payment');
            DECLARE @ReceiptProcessId INT = (SELECT Id FROM PlatformSettings.Processes WHERE Name = N'Receipt');
            IF @PaymentProcessId IS NULL OR @ReceiptProcessId IS NULL
                THROW 51000, 'Payment or Receipt process is missing in PlatformSettings.Processes.', 1;

            INSERT INTO PlatformSettings.ProcessStatuses (ProcessId, StatusId, ColorId, CreatedOnUtc)
            SELECT @ReceiptProcessId, ps.StatusId, ps.ColorId, SYSUTCDATETIME()
            FROM PlatformSettings.ProcessStatuses ps
            WHERE ps.ProcessId = @PaymentProcessId
              AND NOT EXISTS (
                  SELECT 1
                  FROM PlatformSettings.ProcessStatuses existing
                  WHERE existing.ProcessId = @ReceiptProcessId
                    AND existing.StatusId = ps.StatusId);

            UPDATE r
            SET r.ColorId = p.ColorId,
                r.ModifiedOnUtc = SYSUTCDATETIME()
            FROM PlatformSettings.ProcessStatuses r
            INNER JOIN PlatformSettings.ProcessStatuses p
                ON p.ProcessId = @PaymentProcessId AND p.StatusId = r.StatusId
            WHERE r.ProcessId = @ReceiptProcessId
              AND (r.ColorId IS NULL OR r.ColorId <> p.ColorId);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DECLARE @ReceiptProcessId INT = (SELECT Id FROM PlatformSettings.Processes WHERE Name = N'Receipt');
            IF @ReceiptProcessId IS NOT NULL
                DELETE FROM PlatformSettings.ProcessStatuses WHERE ProcessId = @ReceiptProcessId;
            """);
    }
}