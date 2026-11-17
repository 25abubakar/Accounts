using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261111150000_ConsolidateLegacyRoznamcha")]
public sealed class ConsolidateLegacyRoznamcha : Migration
{
    private static void DeployBatches(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = typeof(ConsolidateLegacyRoznamcha).Assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        foreach (var batch in Regex.Split(
                     reader.ReadToEnd(),
                     @"^\s*GO\s*$",
                     RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch))
                migrationBuilder.Sql(batch);
        }
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "LegacyOrganizationId",
            table: "Tenants",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(name: "LegacyOrganizationId", table: "RoznamchaEntries", type: "int", nullable: true);
        migrationBuilder.AddColumn<int>(name: "LegacyEntryId", table: "RoznamchaEntries", type: "int", nullable: true);

        migrationBuilder.DropForeignKey(name: "FK_RoznamchaEntryProcessLogs_Entry", table: "RoznamchaEntryProcessLogs");
        migrationBuilder.AlterColumn<long>(
            name: "RoznamchaEntryId",
            table: "RoznamchaEntryProcessLogs",
            type: "bigint",
            nullable: true,
            oldClrType: typeof(long),
            oldType: "bigint");
        migrationBuilder.AddColumn<int>(name: "LegacyLogId", table: "RoznamchaEntryProcessLogs", type: "int", nullable: true);
        migrationBuilder.AddColumn<int>(name: "LegacyOrganizationId", table: "RoznamchaEntryProcessLogs", type: "int", nullable: true);
        migrationBuilder.AddColumn<int>(name: "LegacyEntryId", table: "RoznamchaEntryProcessLogs", type: "int", nullable: true);
        migrationBuilder.AddColumn<string>(name: "LegacyEntryRef", table: "RoznamchaEntryProcessLogs", type: "nvarchar(80)", maxLength: 80, nullable: true);
        migrationBuilder.AddColumn<int>(name: "LegacyProcessId", table: "RoznamchaEntryProcessLogs", type: "int", nullable: true);
        migrationBuilder.AddColumn<string>(name: "LegacySettledEntryRef", table: "RoznamchaEntryProcessLogs", type: "nvarchar(80)", maxLength: 80, nullable: true);
        migrationBuilder.AddColumn<string>(name: "LegacyUpdatedByUserId", table: "RoznamchaEntryProcessLogs", type: "nvarchar(450)", maxLength: 450, nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "LegacyCreatedOnUtc", table: "RoznamchaEntryProcessLogs", type: "datetime2", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "LegacyUpdatedOnUtc", table: "RoznamchaEntryProcessLogs", type: "datetime2", nullable: true);
        migrationBuilder.AddForeignKey(
            name: "FK_RoznamchaEntryProcessLogs_Entry",
            table: "RoznamchaEntryProcessLogs",
            column: "RoznamchaEntryId",
            principalTable: "RoznamchaEntries",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.DropForeignKey(name: "FK_RoznamchaEntryAccesses_Entry", table: "RoznamchaEntryAccesses");
        migrationBuilder.DropIndex(name: "IX_RoznamchaEntryAccesses_Tenant_Entry_Department", table: "RoznamchaEntryAccesses");
        migrationBuilder.DropIndex(name: "IX_RoznamchaEntryAccesses_TenantId_RoznamchaEntryId_DepartmentId_StaffId", table: "RoznamchaEntryAccesses");
        migrationBuilder.AlterColumn<long>(
            name: "RoznamchaEntryId",
            table: "RoznamchaEntryAccesses",
            type: "bigint",
            nullable: true,
            oldClrType: typeof(long),
            oldType: "bigint");
        migrationBuilder.AddColumn<int>(name: "LegacyAccessId", table: "RoznamchaEntryAccesses", type: "int", nullable: true);
        migrationBuilder.AddColumn<int>(name: "LegacyEntryId", table: "RoznamchaEntryAccesses", type: "int", nullable: true);
        migrationBuilder.CreateIndex(
            name: "IX_RoznamchaEntryAccesses_TenantId_RoznamchaEntryId_DepartmentId_StaffId",
            table: "RoznamchaEntryAccesses",
            columns: new[] { "TenantId", "RoznamchaEntryId", "DepartmentId", "StaffId" },
            unique: true,
            filter: "[RoznamchaEntryId] IS NOT NULL");
        migrationBuilder.AddForeignKey(
            name: "FK_RoznamchaEntryAccesses_Entry",
            table: "RoznamchaEntryAccesses",
            column: "RoznamchaEntryId",
            principalTable: "RoznamchaEntries",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.DropIndex(name: "IX_RoznamchaEntries_Tenant_Ref", table: "RoznamchaEntries");
        migrationBuilder.CreateIndex(
            name: "IX_Tenants_LegacyOrganizationId",
            table: "Tenants",
            column: "LegacyOrganizationId",
            unique: true,
            filter: "[LegacyOrganizationId] IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_RoznamchaEntries_LegacyOrganizationId_LegacyEntryId",
            table: "RoznamchaEntries",
            columns: new[] { "LegacyOrganizationId", "LegacyEntryId" },
            unique: true,
            filter: "[LegacyOrganizationId] IS NOT NULL AND [LegacyEntryId] IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_RoznamchaEntryProcessLogs_LegacyLogId",
            table: "RoznamchaEntryProcessLogs",
            column: "LegacyLogId",
            unique: true,
            filter: "[LegacyLogId] IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_RoznamchaEntryAccesses_LegacyAccessId",
            table: "RoznamchaEntryAccesses",
            column: "LegacyAccessId",
            unique: true,
            filter: "[LegacyAccessId] IS NOT NULL");

        DeployBatches(
            migrationBuilder,
            "Accounts.Sql.Fixes.Consolidate_LegacyRoznamcha.sql");

        migrationBuilder.CreateIndex(
            name: "IX_RoznamchaEntries_Tenant_Ref",
            table: "RoznamchaEntries",
            columns: new[] { "TenantId", "Ref" },
            unique: true,
            filter: "[Ref] IS NOT NULL AND [LegacyEntryId] IS NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "The legacy Roznamcha tables are deliberately removed after verified consolidation; restore the pre-consolidation database backup to reverse this migration.");
}
