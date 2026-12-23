using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261222183000_OpenRozWorkflowToAllTenantStaff")]
public sealed class OpenRozWorkflowToAllTenantStaff : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            SET XACT_ABORT ON;

            DECLARE @Routes TABLE (Route nvarchar(200) NOT NULL PRIMARY KEY);
            INSERT INTO @Routes (Route) VALUES (N'/accounts/payment-roz'), (N'/accounts/receipt-roz');

            DECLARE @Menus TABLE (MenuId int NOT NULL PRIMARY KEY, Route nvarchar(200) NOT NULL);
            INSERT INTO @Menus (MenuId, Route)
            SELECT m.Id, LOWER(LTRIM(RTRIM(m.Route)))
            FROM dbo.Menus m
            INNER JOIN @Routes r ON LOWER(LTRIM(RTRIM(m.Route))) = r.Route
            WHERE m.IsActive = 1;

            IF NOT EXISTS (SELECT 1 FROM @Menus)
                RETURN;

            INSERT INTO dbo.Features (FeatureKey, FeatureName, Module, Description, CreatedDate)
            SELECT CONCAT(N'MENU_', m.MenuId, N'_', cap.ActionKey),
                   CONCAT(CASE WHEN m.Route = N'/accounts/payment-roz' THEN N'Payment (ROZ)' ELSE N'Receipt (ROZ)' END, N' - ', cap.ActionName),
                   N'Menu',
                   cap.Description,
                   SYSUTCDATETIME()
            FROM @Menus m
            CROSS JOIN (VALUES
                (N'VIEW', N'View', N'Open the screen.'),
                (N'ADD', N'Add', N'Enter new entries.'),
                (N'EDIT', N'Edit', N'Verify or approve entries.'),
                (N'PROCESS', N'Process', N'Verify or approve entries.'),
                (N'SETTLE', N'Settle', N'Settle entries with the bank.')
            ) cap(ActionKey, ActionName, Description)
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.Features f
                WHERE f.FeatureKey = CONCAT(N'MENU_', m.MenuId, N'_', cap.ActionKey)
            );

            INSERT INTO dbo.MenuPermissions (MenuId, PermissionId)
            SELECT m.MenuId, f.PermissionId
            FROM @Menus m
            INNER JOIN dbo.Features f ON f.FeatureKey IN (
                CONCAT(N'MENU_', m.MenuId, N'_VIEW'),
                CONCAT(N'MENU_', m.MenuId, N'_ADD'),
                CONCAT(N'MENU_', m.MenuId, N'_EDIT'),
                CONCAT(N'MENU_', m.MenuId, N'_PROCESS'),
                CONCAT(N'MENU_', m.MenuId, N'_SETTLE')
            )
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.MenuPermissions mp
                WHERE mp.MenuId = m.MenuId AND mp.PermissionId = f.PermissionId
            );

            INSERT INTO dbo.StaffMenuAccess (StaffId, MenuId, IsAllow, GrantedBy, GrantedDate)
            SELECT sv.StaffId, m.MenuId, 1, N'Org ROZ workflow open', SYSUTCDATETIME()
            FROM dbo.StaffVacancy sv
            INNER JOIN dbo.TenantMenuPermissions tmp
                ON tmp.TenantId = sv.TenantId AND tmp.IsAllow = 1
            INNER JOIN @Menus m ON m.MenuId = tmp.MenuId
            WHERE sv.IsEmploymentActive = 1
              AND NOT EXISTS (
                  SELECT 1 FROM dbo.StaffMenuAccess sma
                  WHERE sma.StaffId = sv.StaffId AND sma.MenuId = m.MenuId
              );

            UPDATE sma
            SET sma.IsAllow = 1,
                sma.GrantedBy = N'Org ROZ workflow open',
                sma.GrantedDate = SYSUTCDATETIME()
            FROM dbo.StaffMenuAccess sma
            INNER JOIN dbo.StaffVacancy sv ON sv.StaffId = sma.StaffId
            INNER JOIN dbo.TenantMenuPermissions tmp
                ON tmp.TenantId = sv.TenantId AND tmp.MenuId = sma.MenuId AND tmp.IsAllow = 1
            INNER JOIN @Menus m ON m.MenuId = sma.MenuId
            WHERE sv.IsEmploymentActive = 1
              AND sma.IsAllow = 0;

            MERGE dbo.AccessFeatures AS target
            USING (
                SELECT sma.Id AS StaffMenuAccessId, f.PermissionId
                FROM dbo.StaffMenuAccess sma
                INNER JOIN dbo.StaffVacancy sv ON sv.StaffId = sma.StaffId
                INNER JOIN @Menus m ON m.MenuId = sma.MenuId
                INNER JOIN dbo.TenantMenuPermissions tmp
                    ON tmp.TenantId = sv.TenantId AND tmp.MenuId = sma.MenuId AND tmp.IsAllow = 1
                INNER JOIN dbo.Features f ON f.FeatureKey IN (
                    CONCAT(N'MENU_', m.MenuId, N'_VIEW'),
                    CONCAT(N'MENU_', m.MenuId, N'_ADD'),
                    CONCAT(N'MENU_', m.MenuId, N'_EDIT'),
                    CONCAT(N'MENU_', m.MenuId, N'_PROCESS'),
                    CONCAT(N'MENU_', m.MenuId, N'_SETTLE')
                )
                WHERE sv.IsEmploymentActive = 1
                  AND sma.IsAllow = 1
            ) AS source
            ON target.StaffMenuAccessId = source.StaffMenuAccessId
            AND target.PermissionId = source.PermissionId
            WHEN MATCHED THEN UPDATE SET IsAllow = 1
            WHEN NOT MATCHED THEN
                INSERT (StaffMenuAccessId, PermissionId, IsAllow)
                VALUES (source.StaffMenuAccessId, source.PermissionId, 1);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Workflow grants stay in place so a downgrade cannot silently lock settlement.
    }
}
