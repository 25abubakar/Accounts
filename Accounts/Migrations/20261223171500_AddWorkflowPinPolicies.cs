using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261223171500_AddWorkflowPinPolicies")]
public sealed class AddWorkflowPinPolicies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.WorkflowPinPolicies', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.WorkflowPinPolicies
                (
                    TenantId int NOT NULL,
                    ProcessCode nvarchar(50) NOT NULL,
                    ActionCode nvarchar(30) NOT NULL,
                    Required bit NOT NULL,
                    UpdatedByUserId nvarchar(450) NOT NULL,
                    UpdatedOnUtc datetime2 NOT NULL,
                    CONSTRAINT PK_WorkflowPinPolicies PRIMARY KEY (TenantId, ProcessCode, ActionCode),
                    CONSTRAINT FK_WorkflowPinPolicies_Tenants_TenantId
                        FOREIGN KEY (TenantId) REFERENCES dbo.Tenants (Id)
                );
            END
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS dbo.WorkflowPinPolicies;");
}
