using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <summary>
/// Repairs the first legacy EOB group-code import. The legacy table left many
/// SAASC-owned rules with a null OrganizationId, but they were not global
/// business rules. OCR runtime data is scoped by SaaS Tenant.Id.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261202120000_RepairEobGroupCodeRuleTenantScope")]
public sealed class RepairEobGroupCodeRuleTenantScope : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- All 95 legacy rows belong to SAASC (legacy organization 204),
            -- including the 77 rows whose legacy OrganizationId was null.
            -- Resolve the SaaS tenant id rather than hard-coding tenant 3.
            -- Remove only native rules that duplicate an imported legacy key;
            -- the legacy row/id remains canonical.
            DELETE native
            FROM dbo.tblEOBGrpCodeRules native
            INNER JOIN dbo.Tenants tenant
                ON tenant.LegacyOrganizationId = 204
               AND tenant.Id = native.OrgId
            INNER JOIN dbo.tblEOBGrpCodeRules legacy
                ON legacy.Id BETWEEN 1 AND 96
               AND legacy.Id <> 37
               AND ISNULL(legacy.Grp_Code, N'') = ISNULL(native.Grp_Code, N'')
               AND ISNULL(legacy.Code, N'') = ISNULL(native.Code, N'')
            WHERE native.Id > 96;

            UPDATE rules
            SET OrgId = tenant.Id
            FROM dbo.tblEOBGrpCodeRules rules
            INNER JOIN dbo.Tenants tenant
                ON tenant.LegacyOrganizationId = 204
            WHERE rules.Id BETWEEN 1 AND 96
              AND rules.Id <> 37
              AND (rules.OrgId IS NULL OR rules.OrgId = 204);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE rules
            SET OrgId = CASE WHEN rules.Id BETWEEN 1 AND 78 THEN NULL ELSE 204 END
            FROM dbo.tblEOBGrpCodeRules rules
            INNER JOIN dbo.Tenants tenant
                ON tenant.LegacyOrganizationId = 204
               AND tenant.Id = rules.OrgId
            WHERE rules.Id BETWEEN 1 AND 96
              AND rules.Id <> 37;
            """);
    }
}
