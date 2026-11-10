using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110170000_AddPayrollLegacySourceTables")]
public sealed class AddPayrollLegacySourceTables : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PayrollPeriodAdjustments",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                TenantId = table.Column<int>(type: "int", nullable: false),
                OrganizationId = table.Column<int>(type: "int", nullable: true),
                PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StaffId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                Remarks = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                CreatedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_PayrollPeriodAdjustments", x => x.Id));

        migrationBuilder.CreateTable(
            name: "PayrollHourlyPays",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                TenantId = table.Column<int>(type: "int", nullable: false),
                OrganizationId = table.Column<int>(type: "int", nullable: true),
                PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StaffId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Year = table.Column<int>(type: "int", nullable: false),
                Month = table.Column<int>(type: "int", nullable: false),
                WorkMinutes = table.Column<int>(type: "int", nullable: false),
                RatePerMinute = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                TotalPay = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Remarks = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                CreatedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_PayrollHourlyPays", x => x.Id));

        migrationBuilder.CreateTable(
            name: "PayrollMonthlyAdjustments",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                TenantId = table.Column<int>(type: "int", nullable: false),
                OrganizationId = table.Column<int>(type: "int", nullable: true),
                PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StaffId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Year = table.Column<int>(type: "int", nullable: false),
                Month = table.Column<int>(type: "int", nullable: false),
                AdjustmentAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                LoanAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Remarks = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                IsApproved = table.Column<bool>(type: "bit", nullable: false),
                CreatedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_PayrollMonthlyAdjustments", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_PayrollPeriodAdjustments_TenantId_OrganizationId",
            table: "PayrollPeriodAdjustments",
            columns: new[] { "TenantId", "OrganizationId" });

        migrationBuilder.CreateIndex(
            name: "IX_PayrollPeriodAdjustments_TenantId_PersonId_StartDate",
            table: "PayrollPeriodAdjustments",
            columns: new[] { "TenantId", "PersonId", "StartDate" });

        migrationBuilder.CreateIndex(
            name: "IX_PayrollHourlyPays_TenantId_OrganizationId_Year_Month",
            table: "PayrollHourlyPays",
            columns: new[] { "TenantId", "OrganizationId", "Year", "Month" });

        migrationBuilder.CreateIndex(
            name: "IX_PayrollHourlyPays_TenantId_PersonId_Year_Month",
            table: "PayrollHourlyPays",
            columns: new[] { "TenantId", "PersonId", "Year", "Month" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PayrollMonthlyAdjustments_TenantId_OrganizationId_Year_Month",
            table: "PayrollMonthlyAdjustments",
            columns: new[] { "TenantId", "OrganizationId", "Year", "Month" });

        migrationBuilder.CreateIndex(
            name: "IX_PayrollMonthlyAdjustments_TenantId_PersonId_Year_Month",
            table: "PayrollMonthlyAdjustments",
            columns: new[] { "TenantId", "PersonId", "Year", "Month" },
            unique: true);

        migrationBuilder.AddColumn<int>(
            name: "OrganizationId",
            table: "PayrollRuns",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RoznamchaBatchReference",
            table: "PayrollRuns",
            type: "nvarchar(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "RoznamchaPostedOnUtc",
            table: "PayrollRuns",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "OrganizationId",
            table: "PayrollLines",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ScaleIncrementCount",
            table: "PayrollLines",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<decimal>(
            name: "MonthlyAdjustmentAmount",
            table: "PayrollLines",
            type: "decimal(18,2)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "LoanAmount",
            table: "PayrollLines",
            type: "decimal(18,2)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.CreateIndex(
            name: "IX_PayrollRuns_TenantId_OrganizationId_Year_Month",
            table: "PayrollRuns",
            columns: new[] { "TenantId", "OrganizationId", "Year", "Month" });

        migrationBuilder.CreateIndex(
            name: "IX_PayrollLines_TenantId_OrganizationId_Year_Month",
            table: "PayrollLines",
            columns: new[] { "TenantId", "OrganizationId", "Year", "Month" });

        migrationBuilder.AddColumn<int>(
            name: "PayrollStaffAccountCategoryId",
            table: "AccountsModuleSettings",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PayrollDisbursementFromAccountId",
            table: "AccountsModuleSettings",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PayrollEntryStatusId",
            table: "AccountsModuleSettings",
            type: "int",
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE pl
            SET pl.OrganizationId = d.OrganizationId
            FROM dbo.PayrollLines pl
            INNER JOIN dbo.vw_StaffDirectory d
                ON d.TenantId = pl.TenantId AND d.PersonId = pl.PersonId
            WHERE pl.OrganizationId IS NULL AND d.OrganizationId IS NOT NULL;
            """);

        foreach (var name in new[] { "GenerateMonthly", "RecalculateRunTotals" })
        {
            using var stream = typeof(AddPayrollLegacySourceTables).Assembly.GetManifestResourceStream(
                $"Accounts.Migrations.Sql.20261110170000_{name}.sql")!;
            using var reader = new StreamReader(stream);
            foreach (var batch in Regex.Split(reader.ReadToEnd(), @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
                if (!string.IsNullOrWhiteSpace(batch))
                    migrationBuilder.Sql(batch);
        }
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Back up payroll legacy source data before rollback.");
}
