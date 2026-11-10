using Accounts.Data;
using Accounts.Services.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110180000_AddProcessAuthorityPinProtected")]
public sealed class AddProcessAuthorityPinProtected : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PinProtected",
            table: "ProcessActionAuthorities",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        var services = new ServiceCollection();
        services.AddDataProtection().SetApplicationName("Accounts");
        var provider = services.BuildServiceProvider();
        var dataProtection = provider.GetRequiredService<IDataProtectionProvider>();
        var protector = dataProtection.CreateProtector("Accounts.ProcessActionAuthority.Pin.v1");
        const string pin = "12345";

        var hash = ProcessAuthorityPinHasher.Hash(pin);
        var protectedPin = protector.Protect(pin);
        var escapedHash = hash.Replace("'", "''");
        var escapedProtected = protectedPin.Replace("'", "''");

        migrationBuilder.Sql(
            $"""
            UPDATE dbo.ProcessActionAuthorities
            SET PinHash = NULL,
                PinProtected = NULL,
                PinUpdatedOnUtc = NULL
            WHERE ProcessCode = N'PAYROLL' AND ActionCode IN (N'CREATE', N'VERIFY');

            UPDATE dbo.ProcessActionAuthorities
            SET PinHash = N'{escapedHash}',
                PinProtected = N'{escapedProtected}',
                PinUpdatedOnUtc = SYSUTCDATETIME()
            WHERE (ProcessCode = N'PAYROLL' AND ActionCode IN (N'APPROVE', N'PAY'))
               OR (ProcessCode = N'DEDUCTION' AND ActionCode = N'APPROVE')
               OR (ProcessCode = N'ASSESSMENT' AND ActionCode = N'PAY');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "PinProtected", table: "ProcessActionAuthorities");
}
