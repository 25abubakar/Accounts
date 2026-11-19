using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261117153000_FixTenantStaffRbacOverrides")]
public sealed class FixTenantStaffRbacOverrides : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE OR ALTER PROCEDURE dbo.usp_Rbac_ReplaceStaffAccess
                @StaffIdsJson nvarchar(max),
                @PermissionsJson nvarchar(max),
                @GrantedBy nvarchar(450) = NULL
            AS
            BEGIN
                SET NOCOUNT ON;
                SET XACT_ABORT ON;

                BEGIN TRANSACTION;
                BEGIN TRY
                    CREATE TABLE #Staff
                    (
                        StaffId uniqueidentifier NOT NULL PRIMARY KEY
                    );

                    INSERT #Staff (StaffId)
                    SELECT DISTINCT TRY_CONVERT(uniqueidentifier, [value])
                    FROM OPENJSON(@StaffIdsJson)
                    WHERE TRY_CONVERT(uniqueidentifier, [value]) IS NOT NULL;

                    CREATE TABLE #Permission
                    (
                        MenuId int NOT NULL,
                        PermissionId int NOT NULL,
                        IsTopLevel bit NOT NULL,
                        IsAllow bit NOT NULL,
                        PRIMARY KEY (MenuId, PermissionId)
                    );

                    INSERT #Permission (MenuId, PermissionId, IsTopLevel, IsAllow)
                    SELECT MenuId, PermissionId, IsTopLevel, IsAllow
                    FROM OPENJSON(@PermissionsJson)
                    WITH
                    (
                        MenuId int '$.MenuId',
                        PermissionId int '$.PermissionId',
                        IsTopLevel bit '$.IsTopLevel',
                        IsAllow bit '$.IsAllow'
                    );

                    DELETE access
                    FROM StaffMenuAccess access
                    INNER JOIN #Staff staff ON staff.StaffId = access.StaffId;

                    INSERT StaffMenuAccess (StaffId, MenuId, IsAllow, GrantedBy, GrantedDate)
                    SELECT
                        staff.StaffId,
                        permission.MenuId,
                        CONVERT(bit, COALESCE(MAX(CASE WHEN permission.IsTopLevel = 1
                            THEN CONVERT(int, permission.IsAllow) END), 1)),
                        @GrantedBy,
                        SYSUTCDATETIME()
                    FROM #Staff staff
                    CROSS JOIN #Permission permission
                    GROUP BY staff.StaffId, permission.MenuId;

                    INSERT AccessFeatures (StaffMenuAccessId, PermissionId, IsAllow)
                    SELECT access.Id, permission.PermissionId, permission.IsAllow
                    FROM StaffMenuAccess access
                    INNER JOIN #Staff staff ON staff.StaffId = access.StaffId
                    INNER JOIN #Permission permission ON permission.MenuId = access.MenuId
                    WHERE access.IsAllow = 1
                      AND permission.IsTopLevel = 0;

                    COMMIT TRANSACTION;
                END TRY
                BEGIN CATCH
                    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                    THROW;
                END CATCH
            END
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The corrected procedure is intentionally retained on rollback because the
        // previous version silently discarded explicit DENY overrides.
    }
}
