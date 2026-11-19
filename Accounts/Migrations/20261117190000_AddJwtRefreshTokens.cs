using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261117190000_AddJwtRefreshTokens")]
public sealed class AddJwtRefreshTokens : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Idempotent because some deployments apply the reviewed SQL script
        // separately before enabling automatic EF migrations.
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.JwtRefreshTokens', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.JwtRefreshTokens
                (
                    Id uniqueidentifier NOT NULL,
                    UserId nvarchar(450) NOT NULL,
                    TokenHash nvarchar(64) NOT NULL,
                    ExpiresOnUtc datetime2 NOT NULL,
                    CreatedOnUtc datetime2 NOT NULL,
                    CreatedByIp nvarchar(45) NULL,
                    UserAgent nvarchar(300) NULL,
                    RevokedOnUtc datetime2 NULL,
                    RevokedByIp nvarchar(45) NULL,
                    ReplacedByTokenHash nvarchar(64) NULL,
                    RevocationReason nvarchar(100) NULL,
                    CONSTRAINT PK_JwtRefreshTokens PRIMARY KEY (Id),
                    CONSTRAINT FK_JwtRefreshTokens_AspNetUsers_UserId
                        FOREIGN KEY (UserId) REFERENCES dbo.AspNetUsers(Id) ON DELETE CASCADE
                );
                CREATE UNIQUE INDEX IX_JwtRefreshTokens_TokenHash
                    ON dbo.JwtRefreshTokens(TokenHash);
                CREATE INDEX IX_JwtRefreshTokens_UserId_ExpiresOnUtc_RevokedOnUtc
                    ON dbo.JwtRefreshTokens(UserId, ExpiresOnUtc, RevokedOnUtc);
            END
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "JwtRefreshTokens");
}
