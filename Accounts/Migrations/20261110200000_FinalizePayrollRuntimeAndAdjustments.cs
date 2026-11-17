using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110200000_FinalizePayrollRuntimeAndAdjustments")]
public sealed class FinalizePayrollRuntimeAndAdjustments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CreatedByUserId",
            table: "PayrollPeriodAdjustments",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "CreatedByName",
            table: "PayrollPeriodAdjustments",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "UpdatedByUserId",
            table: "PayrollPeriodAdjustments",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "UpdatedByName",
            table: "PayrollPeriodAdjustments",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Payroll adjustment audit identity cannot be safely rolled back.");
}
