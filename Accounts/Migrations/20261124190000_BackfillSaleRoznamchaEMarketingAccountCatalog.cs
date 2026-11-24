using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124190000_BackfillSaleRoznamchaEMarketingAccountCatalog")]
public sealed class BackfillSaleRoznamchaEMarketingAccountCatalog : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        const string resourceName =
            "Accounts.Sql.Apply.Apply_SaleRoznamcha_EMarketingAccountCatalog.sql";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing migration resource '{resourceName}'.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Source Accounts data is authoritative. The backfill is intentionally
        // non-destructive and is not removed during a migration rollback.
    }
}
