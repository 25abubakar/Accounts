using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <inheritdoc />
public partial class NormalizeBankStatementLegacyAttachmentPaths : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            UPDATE dbo.BankStatements
            SET Attachment = RIGHT(
                REPLACE(Attachment, '\', '/'),
                CHARINDEX('/', REVERSE(REPLACE(Attachment, '\', '/'))) - 1)
            WHERE Attachment LIKE 'uploads/%' OR Attachment LIKE 'uploads\%';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Paths cannot be reconstructed without the original tenant folder layout.
    }
}