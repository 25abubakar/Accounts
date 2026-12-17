using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <inheritdoc />
public partial class NormalizeLibraryLegacyStoredPaths : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            UPDATE dbo.LibraryDocuments
            SET StoredFileName = CONCAT(
                'Photos/',
                RIGHT(
                    REPLACE(StoredFileName, '\', '/'),
                    CHARINDEX('/', REVERSE(REPLACE(StoredFileName, '\', '/'))) - 1))
            WHERE StoredFileName LIKE 'uploads/library/%' OR StoredFileName LIKE 'uploads\library\%';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}