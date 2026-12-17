using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261215120000_ConfigureSaascPaymentRozWorkflowPermissions")]
public sealed class ConfigureSaascPaymentRozWorkflowPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            SET XACT_ABORT ON;

            DECLARE @SettleLoginId nvarchar(50) = N'SAA10002';
            DECLARE @TenantId int;
            DECLARE @StaffSettle uniqueidentifier;
            DECLARE @MenuId int;

            SELECT TOP (1)
                @TenantId = sv.TenantId,
                @StaffSettle = sv.StaffId
            FROM dbo.StaffVacancy sv
            WHERE UPPER(LTRIM(RTRIM(sv.LoginId))) = @SettleLoginId
            ORDER BY sv.StaffId;

            SELECT TOP (1) @MenuId = m.Id
            FROM dbo.Menus m
            WHERE m.IsActive = 1
              AND LOWER(LTRIM(RTRIM(m.Route))) = N'/accounts/payment-roz'
            ORDER BY m.Id;

            IF @TenantId IS NOT NULL AND @StaffSettle IS NOT NULL AND @MenuId IS NOT NULL
            BEGIN
                DECLARE @ProcessKey nvarchar(100) = CONCAT(N'MENU_', @MenuId, N'_PROCESS');
                DECLARE @SettleKey nvarchar(100) = CONCAT(N'MENU_', @MenuId, N'_SETTLE');

                INSERT INTO dbo.Features (FeatureKey, FeatureName, Module, Description, CreatedDate)
                SELECT source.FeatureKey, source.FeatureName, N'Menu', source.Description, SYSUTCDATETIME()
                FROM (VALUES
                    (@ProcessKey, N'Payment (ROZ) - Process', N'Verify or approve Payment Roz entries.'),
                    (@SettleKey, N'Payment (ROZ) - Settle', N'Settle Payment Roz entries with the bank.'))
                    AS source(FeatureKey, FeatureName, Description)
                WHERE NOT EXISTS
                (
                    SELECT 1 FROM dbo.Features f WHERE f.FeatureKey = source.FeatureKey
                );

                DECLARE @PermProcess int = (SELECT TOP (1) PermissionId FROM dbo.Features WHERE FeatureKey = @ProcessKey);
                DECLARE @PermSettle int = (SELECT TOP (1) PermissionId FROM dbo.Features WHERE FeatureKey = @SettleKey);

                INSERT INTO dbo.MenuPermissions (MenuId, PermissionId)
                SELECT @MenuId, permission.PermissionId
                FROM (VALUES (@PermProcess), (@PermSettle)) permission(PermissionId)
                WHERE NOT EXISTS
                (
                    SELECT 1 FROM dbo.MenuPermissions mp
                    WHERE mp.MenuId = @MenuId AND mp.PermissionId = permission.PermissionId
                );

                IF EXISTS
                (
                    SELECT 1 FROM dbo.StaffMenuAccess
                    WHERE StaffId = @StaffSettle AND MenuId = @MenuId
                )
                BEGIN
                    UPDATE dbo.StaffMenuAccess
                    SET IsAllow = 1,
                        GrantedBy = N'SAASC Payment Roz workflow setup',
                        GrantedDate = SYSUTCDATETIME()
                    WHERE StaffId = @StaffSettle AND MenuId = @MenuId;
                END
                ELSE
                BEGIN
                    INSERT INTO dbo.StaffMenuAccess (StaffId, MenuId, IsAllow, GrantedBy, GrantedDate)
                    VALUES (@StaffSettle, @MenuId, 1, N'SAASC Payment Roz workflow setup', SYSUTCDATETIME());
                END;

                MERGE dbo.AccessFeatures AS target
                USING
                (
                    SELECT sma.Id AS StaffMenuAccessId, @PermProcess AS PermissionId
                    FROM dbo.StaffMenuAccess sma
                    INNER JOIN dbo.StaffVacancy sv ON sv.StaffId = sma.StaffId
                    WHERE sv.TenantId = @TenantId
                      AND sma.MenuId = @MenuId
                      AND sma.IsAllow = 1
                ) AS source
                ON target.StaffMenuAccessId = source.StaffMenuAccessId
                AND target.PermissionId = source.PermissionId
                WHEN MATCHED THEN UPDATE SET IsAllow = 1
                WHEN NOT MATCHED THEN
                    INSERT (StaffMenuAccessId, PermissionId, IsAllow)
                    VALUES (source.StaffMenuAccessId, source.PermissionId, 1);

                MERGE dbo.AccessFeatures AS target
                USING
                (
                    SELECT sma.Id AS StaffMenuAccessId,
                           @PermSettle AS PermissionId,
                           CONVERT(bit, CASE WHEN sma.StaffId = @StaffSettle THEN 1 ELSE 0 END) AS IsAllow
                    FROM dbo.StaffMenuAccess sma
                    INNER JOIN dbo.StaffVacancy sv ON sv.StaffId = sma.StaffId
                    WHERE sv.TenantId = @TenantId
                      AND sma.MenuId = @MenuId
                ) AS source
                ON target.StaffMenuAccessId = source.StaffMenuAccessId
                AND target.PermissionId = source.PermissionId
                WHEN MATCHED THEN UPDATE SET IsAllow = source.IsAllow
                WHEN NOT MATCHED THEN
                    INSERT (StaffMenuAccessId, PermissionId, IsAllow)
                    VALUES (source.StaffMenuAccessId, source.PermissionId, source.IsAllow);
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Authority data is intentionally retained on downgrade to avoid silently
        // widening settlement access through the legacy EDIT fallback.
    }
}
