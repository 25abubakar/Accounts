using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <summary>
/// Re-deploys procedures for databases that recorded earlier migrations before batch-split fix.
/// Tenant-scoped logic inside each procedure is unchanged (TenantId filters per organization).
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203161000_FixStoredProcedureMigrationDeploy")]
public sealed class FixStoredProcedureMigrationDeploy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // One procedure per Sql() call — never two CREATE PROCEDURE statements in the same EF batch.
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(
            MigrationStoredProcedures.ReadProcedureBody(
                "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_InventoryStockAdd.sql")));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(
            MigrationStoredProcedures.ReadProcedureBody(
                "Accounts.Sql.StoredProcedures.usp_SaleRoznamcha_DailySaleCreate.sql")));
    }
}