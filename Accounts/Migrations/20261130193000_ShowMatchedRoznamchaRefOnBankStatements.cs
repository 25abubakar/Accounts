using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

/// <summary>
/// Restores LTAccount Bank Statement Acct_Ref semantics: a settled statement row shows
/// the Roznamcha Ref it matched, not the imported statement account-number column.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261130193000_ShowMatchedRoznamchaRefOnBankStatements")]
public sealed class ShowMatchedRoznamchaRefOnBankStatements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE OR ALTER PROCEDURE dbo.usp_Accounts_BankStatementList
            @TenantId INT,
            @AccountId INT = NULL,
            @DateFrom DATE = NULL,
            @DateTo DATE = NULL
        AS
        BEGIN
            SET NOCOUNT ON;

            SELECT
                s.Id,
                s.ReferenceNumber AS ReferenceNo,
                s.ChartAccountId AS AccountId,
                CASE
                    WHEN s.IsSettled = 1 THEN COALESCE(
                        NULLIF(LTRIM(RTRIM(matchedRoz.Ref)), N''),
                        NULLIF(LTRIM(RTRIM(s.Remarks)), N''))
                    ELSE NULL
                END AS AccountReference,
                s.ValueDate,
                s.PostingDate,
                s.InstrumentNo,
                s.Description AS TransactionDetails,
                s.TransactionReferenceNumber AS TransactionReferenceNo,
                ISNULL(s.Debit, 0) AS Debit,
                ISNULL(s.Credit, 0) AS Credit,
                ISNULL(s.Balance, 0) AS Balance,
                s.Remarks,
                s.Attachment,
                s.IsReversal,
                cat.AccountName AS AccountName,
                s.IsSettled,
                s.IsManual,
                s.IsMatched,
                s.StatusId,
                s.DateFormat,
                s.ColorId,
                COALESCE(st.Name, N'') AS StatusName,
                directColor.ColorCode AS ColorCode,
                directColor.FontColor AS FontColor
            FROM dbo.BankStatements s
            LEFT JOIN dbo.AccountsChartAccounts cat
                ON cat.Id = s.ChartAccountId
               AND cat.TenantId = s.TenantId
            LEFT JOIN dbo.RoznamchaEntries matchedRoz
                ON matchedRoz.Id = s.MatchedRoznamchaEntryId
               AND matchedRoz.TenantId = s.TenantId
            LEFT JOIN PlatformSettings.Statuses st
                ON st.Id = s.StatusId
            LEFT JOIN PlatformSettings.Colors directColor
                ON directColor.Id = s.ColorId
            WHERE s.TenantId = @TenantId
              AND (@AccountId IS NULL OR s.ChartAccountId = @AccountId)
              AND (@DateFrom IS NULL OR ISNULL(s.PostingDate, ISNULL(s.ValueDate, s.StatementDate)) >= @DateFrom)
              AND (@DateTo IS NULL OR ISNULL(s.PostingDate, ISNULL(s.ValueDate, s.StatementDate)) <= @DateTo)
            ORDER BY ISNULL(s.PostingDate, ISNULL(s.ValueDate, s.StatementDate)) DESC, s.Id DESC;
        END
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
