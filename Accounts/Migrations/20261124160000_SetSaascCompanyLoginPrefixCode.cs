using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <inheritdoc />
public partial class SetSaascCompanyLoginPrefixCode : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            UPDATE dbo.OrganizationTree
            SET Code = N'SA'
            WHERE Id = 204 AND Label = N'Company' AND (Code IS NULL OR Code = N'SAA');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            UPDATE dbo.OrganizationTree
            SET Code = N'SAA'
            WHERE Id = 204 AND Label = N'Company' AND Code = N'SA';
            """);
    }
}