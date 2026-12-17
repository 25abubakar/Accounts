using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <summary>
/// Restores the Process 20 (legacy ReProcessClaimClearList) EOB status palette.
/// These are global workflow masters; tenant-owned claim/payment rows are not changed.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261216170000_RestoreLegacyCptsProcessedEobStatusColors")]
public sealed class RestoreLegacyCptsProcessedEobStatusColors : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            SET NOCOUNT ON;

            IF OBJECT_ID(N'dbo.tblStatus', N'U') IS NULL
               OR OBJECT_ID(N'dbo.tblColor', N'U') IS NULL
               OR OBJECT_ID(N'dbo.tblProcessStatus', N'U') IS NULL
                RETURN;

            DECLARE @Colors TABLE
            (
                Id int NOT NULL PRIMARY KEY,
                ColorCode nvarchar(50) NOT NULL,
                FontColor nvarchar(50) NULL
            );

            INSERT INTO @Colors (Id, ColorCode, FontColor) VALUES
                (3,  N'#E50533', N'#FFFFFF'),
                (6,  N'#23C008', N'#FFFFFF'),
                (8,  N'#2BFA06', NULL),
                (9,  N'#0f07f2', N'#FFFFFF'),
                (12, N'#05F8F3', NULL),
                (15, N'#f2f07e', NULL),
                (16, N'#e5fc72', NULL),
                (17, N'#af05f7', N'#FFFFFF'),
                (18, N'#c457f2', N'#FFFFFF'),
                (19, N'#d388f2', NULL),
                (22, N'#ccccff', NULL),
                (24, N'#e872b9', N'#FFFFFF'),
                (27, N'#FCC6FF', NULL),
                (28, N'#A35C7A', N'#FFFFFF'),
                (32, N'#FFC55C', NULL);

            UPDATE c
               SET c.ColorCode = e.ColorCode,
                   c.FontColor = e.FontColor
            FROM dbo.tblColor c
            INNER JOIN @Colors e ON e.Id = c.Id;

            IF EXISTS (SELECT 1 FROM @Colors e WHERE NOT EXISTS (SELECT 1 FROM dbo.tblColor c WHERE c.Id = e.Id))
            BEGIN
                SET IDENTITY_INSERT dbo.tblColor ON;
                INSERT INTO dbo.tblColor (Id, ColorCode, FontColor, OrganizationId)
                SELECT e.Id, e.ColorCode, e.FontColor, NULL
                FROM @Colors e
                WHERE NOT EXISTS (SELECT 1 FROM dbo.tblColor c WHERE c.Id = e.Id);
                SET IDENTITY_INSERT dbo.tblColor OFF;
            END;

            DECLARE @Statuses TABLE
            (
                Id int NOT NULL PRIMARY KEY,
                StatusName nvarchar(100) NOT NULL
            );

            INSERT INTO @Statuses (Id, StatusName) VALUES
                (12,   N'inActive'),
                (19,   N'Pending'),
                (1048, N'Under-Process'),
                (1050, N'Re Process'),
                (1059, N'Paid'),
                (1072, N'Cleared'),
                (1074, N'NFA'),
                (1077, N'CALL'),
                (1078, N'IMS Updated'),
                (1079, N'Non Economical'),
                (1080, N'PR-Paid'),
                (1085, N'Closed'),
                (1089, N'Appeal'),
                (1090, N'Re Bill'),
                (1091, N'Re Submit'),
                (1092, N'Denied'),
                (1093, N'Not Payable'),
                (1097, N'Adjusted'),
                (1098, N'Secondary (M)');

            UPDATE s
               SET s.StatusName = e.StatusName
            FROM dbo.tblStatus s
            INNER JOIN @Statuses e ON e.Id = s.Id;

            IF EXISTS (SELECT 1 FROM @Statuses e WHERE NOT EXISTS (SELECT 1 FROM dbo.tblStatus s WHERE s.Id = e.Id))
            BEGIN
                SET IDENTITY_INSERT dbo.tblStatus ON;
                INSERT INTO dbo.tblStatus (Id, StatusName, OrganizationId)
                SELECT e.Id, e.StatusName, NULL
                FROM @Statuses e
                WHERE NOT EXISTS (SELECT 1 FROM dbo.tblStatus s WHERE s.Id = e.Id);
                SET IDENTITY_INSERT dbo.tblStatus OFF;
            END;

            DECLARE @Mappings TABLE
            (
                Id int NOT NULL PRIMARY KEY,
                StatusId int NOT NULL,
                ColorId int NOT NULL,
                SortValue int NULL
            );

            INSERT INTO @Mappings (Id, StatusId, ColorId, SortValue) VALUES
                (78,  19,   16, 1),
                (79,  1048, 27, NULL),
                (82,  1050, 15, NULL),
                (101, 1059, 6,  10),
                (116, 1072, 24, NULL),
                (118, 1074, 3,  NULL),
                (121, 1077, 17, 7),
                (122, 1078, 28, 6),
                (123, 1079, 22, NULL),
                (124, 1080, 8,  9),
                (134, 1085, 19, 13),
                (152, 1089, 18, 8),
                (153, 1090, 9,  2),
                (154, 1091, 12, 3),
                (156, 1092, 3,  NULL),
                (157, 1093, 3,  NULL),
                (161, 1097, 17, NULL),
                (162, 1098, 32, 5),
                (163, 12,   3,  NULL);

            UPDATE ps
               SET ps.ColorId = e.ColorId,
                   ps.S_Value = e.SortValue
            FROM dbo.tblProcessStatus ps
            INNER JOIN @Mappings e ON e.StatusId = ps.StatusId
            WHERE ps.ProcessId = 20;

            DECLARE @MappingId int, @StatusId int, @ColorId int, @SortValue int;
            DECLARE mapping_cursor CURSOR LOCAL FAST_FORWARD FOR
                SELECT Id, StatusId, ColorId, SortValue
                FROM @Mappings AS mapping
                WHERE NOT EXISTS
                (
                    SELECT 1
                    FROM dbo.tblProcessStatus ps
                    WHERE ps.ProcessId = 20 AND ps.StatusId = mapping.StatusId
                );

            OPEN mapping_cursor;
            FETCH NEXT FROM mapping_cursor INTO @MappingId, @StatusId, @ColorId, @SortValue;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM dbo.tblProcessStatus WHERE Id = @MappingId)
                BEGIN
                    SET IDENTITY_INSERT dbo.tblProcessStatus ON;
                    INSERT INTO dbo.tblProcessStatus (Id, StatusId, ColorId, S_Value, ProcessId)
                    VALUES (@MappingId, @StatusId, @ColorId, @SortValue, 20);
                    SET IDENTITY_INSERT dbo.tblProcessStatus OFF;
                END
                ELSE
                BEGIN
                    INSERT INTO dbo.tblProcessStatus (StatusId, ColorId, S_Value, ProcessId)
                    VALUES (@StatusId, @ColorId, @SortValue, 20);
                END;

                FETCH NEXT FROM mapping_cursor INTO @MappingId, @StatusId, @ColorId, @SortValue;
            END;
            CLOSE mapping_cursor;
            DEALLOCATE mapping_cursor;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Data-safe rollback: shared legacy master rows must not be deleted.
    }
}
