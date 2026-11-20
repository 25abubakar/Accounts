using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261120143000_AddLibraryRoznamchaContext")]
public sealed class AddLibraryRoznamchaContext : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(ProcedureSql);

    // Keep the result contract stable for deployed clients during rollback.
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(ProcedureSql);

    private const string ProcedureSql = """
        CREATE OR ALTER PROCEDURE dbo.usp_Library_Documents_List
            @TenantId INT,
            @AssetKind NVARCHAR(30),
            @TypeId INT = NULL
        AS
        BEGIN
            SET NOCOUNT ON;
            SELECT d.Id, d.TenantId, d.DocumentReference, d.LibraryTypeId,
                t.Name AS LibraryTypeName, d.LibrarySubTypeId, st.Name AS LibrarySubTypeName,
                d.AssetKind, d.Title, d.Description, d.OriginalFileName, d.StoredFileName,
                d.ContentType, d.FileExtension, d.FileSizeBytes, d.IsActive,
                d.UploadedByUserId, d.CreatedOnUtc, d.UpdatedOnUtc,
                linked.AttachmentReference, linked.CategoryName, linked.AccountName,
                st.Name AS DocumentType, d.Description AS Remarks
            FROM dbo.LibraryDocuments d
            LEFT JOIN dbo.LibraryTypes t ON t.Id = d.LibraryTypeId AND t.ParentId IS NULL
            LEFT JOIN dbo.LibraryTypes st ON st.Id = d.LibrarySubTypeId
            OUTER APPLY (
                SELECT
                    (SELECT STRING_AGG(CAST(x.Ref AS NVARCHAR(MAX)), N', ')
                        WITHIN GROUP (ORDER BY x.TransDate, x.EntryId)
                     FROM (
                        SELECT e.Ref, e.TransDate, e.Id AS EntryId
                        FROM dbo.RoznamchaLibraryDocuments l
                        JOIN dbo.RoznamchaEntries e ON e.Id = l.RoznamchaEntryId AND e.TenantId = l.TenantId
                        WHERE l.LibraryDocumentId = d.Id AND l.TenantId = d.TenantId
                          AND e.IsDeleted = 0 AND e.RoznamchaTypeId IN (1, 2)
                          AND e.Ref IS NOT NULL AND LTRIM(RTRIM(e.Ref)) <> N''
                     ) x) AS AttachmentReference,
                    (SELECT STRING_AGG(CAST(x.Name AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY x.Name)
                     FROM (
                        SELECT DISTINCT toMap.ToCategoryName AS Name
                        FROM dbo.RoznamchaLibraryDocuments l
                        JOIN dbo.RoznamchaEntries e ON e.Id = l.RoznamchaEntryId AND e.TenantId = l.TenantId AND e.IsDeleted = 0
                        JOIN dbo.vw_RoznamchaToAccountCategory toMap
                          ON toMap.ToAccountId = e.ToAccountId AND toMap.TenantId = e.TenantId
                        WHERE l.LibraryDocumentId = d.Id AND l.TenantId = d.TenantId AND e.RoznamchaTypeId IN (1, 2)
                          AND NULLIF(toMap.ToCategoryName, N'') IS NOT NULL
                     ) x) AS CategoryName,
                    (SELECT STRING_AGG(CAST(x.Name AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY x.Name)
                     FROM (
                        SELECT DISTINCT CONCAT(NULLIF(toMap.ToAccountNumber, N''),
                            CASE WHEN NULLIF(toMap.ToAccountNumber, N'') IS NOT NULL AND NULLIF(toMap.ToAccountName, N'') IS NOT NULL THEN N' - ' ELSE N'' END,
                            NULLIF(toMap.ToAccountName, N'')) AS Name
                        FROM dbo.RoznamchaLibraryDocuments l
                        JOIN dbo.RoznamchaEntries e ON e.Id = l.RoznamchaEntryId AND e.TenantId = l.TenantId AND e.IsDeleted = 0
                        JOIN dbo.vw_RoznamchaToAccountCategory toMap
                          ON toMap.ToAccountId = e.ToAccountId AND toMap.TenantId = e.TenantId
                        WHERE l.LibraryDocumentId = d.Id AND l.TenantId = d.TenantId AND e.RoznamchaTypeId IN (1, 2)
                     ) x WHERE NULLIF(x.Name, N'') IS NOT NULL) AS AccountName,
                    (SELECT STRING_AGG(CAST(x.Name AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY x.Name)
                     FROM (
                        SELECT DISTINCT rt.Name
                        FROM dbo.RoznamchaLibraryDocuments l
                        JOIN dbo.RoznamchaEntries e ON e.Id = l.RoznamchaEntryId AND e.TenantId = l.TenantId AND e.IsDeleted = 0
                        JOIN dbo.AccountsRoznamchaTypes rt ON rt.Id = e.RoznamchaTypeId
                        WHERE l.LibraryDocumentId = d.Id AND l.TenantId = d.TenantId AND e.RoznamchaTypeId IN (1, 2)
                     ) x) AS DocumentType
            ) linked
            WHERE d.TenantId = @TenantId
              AND d.AssetKind = @AssetKind
              AND (@TypeId IS NULL OR d.LibraryTypeId = @TypeId)
            ORDER BY d.CreatedOnUtc DESC, d.Id DESC;
        END
        """;
}
