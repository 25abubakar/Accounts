using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[Migration("20261217120000_RoznamchaRefUniqueAllRows")]
public sealed class RoznamchaRefUniqueAllRows : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_RoznamchaEntries_Tenant_Ref",
            table: "RoznamchaEntries");

        migrationBuilder.CreateIndex(
            name: "IX_RoznamchaEntries_Tenant_Ref",
            table: "RoznamchaEntries",
            columns: new[] { "TenantId", "Ref" },
            unique: true,
            filter: "[Ref] IS NOT NULL AND [IsDeleted] = 0");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_RoznamchaEntries_Tenant_Ref",
            table: "RoznamchaEntries");

        migrationBuilder.CreateIndex(
            name: "IX_RoznamchaEntries_Tenant_Ref",
            table: "RoznamchaEntries",
            columns: new[] { "TenantId", "Ref" },
            unique: true,
            filter: "[Ref] IS NOT NULL AND [LegacyEntryId] IS NULL");
    }
}