using System.IO;
using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261208120000_AddLegacyAppointmentIdToBillingAppointments")]
public sealed class AddLegacyAppointmentIdToBillingAppointments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH('dbo.tblAppointment', 'LegacyAppointmentId') IS NULL
    ALTER TABLE dbo.tblAppointment ADD LegacyAppointmentId INT NULL;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.tblAppointment')
      AND name = N'UX_tblAppointment_Tenant_LegacyAppointmentId')
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_tblAppointment_Tenant_LegacyAppointmentId
    ON dbo.tblAppointment (TenantId, LegacyAppointmentId)
    WHERE LegacyAppointmentId IS NOT NULL;
END;
""");

        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_PatientMaster_List.sql");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
DROP INDEX IF EXISTS UX_tblAppointment_Tenant_LegacyAppointmentId ON dbo.tblAppointment;
IF COL_LENGTH('dbo.tblAppointment', 'LegacyAppointmentId') IS NOT NULL
    ALTER TABLE dbo.tblAppointment DROP COLUMN LegacyAppointmentId;
""");
    }

    private static void ApplyEmbeddedProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        var assembly = typeof(ApplicationDbContext).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource {resourceName}.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }
}