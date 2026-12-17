using Microsoft.EntityFrameworkCore;
using Accounts.Data;

namespace Accounts.Services.Services;

/// <summary>
/// Moves binaries from uploads/accounts/{tenant} into legacy ExcelFiles/Photos and normalizes DB paths.
/// Idempotent — safe on every startup until uploads/accounts is empty.
/// </summary>
public static class LegacyWwwrootUploadMigrator
{
    public static async Task RunAsync(IServiceProvider services, string wwwrootPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(wwwrootPath) || !Directory.Exists(wwwrootPath))
            return;

        await NormalizeBankStatementAttachmentsAsync(services, ct);
        await NormalizeLibraryStoredPathsAsync(services, ct);
        MoveUploadsAccountsBinariesToLegacyFolders(wwwrootPath);
        MoveUploadsLibraryBinariesToPhotos(wwwrootPath);
    }

    private static async Task NormalizeLibraryStoredPathsAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var rows = await db.LibraryDocuments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => EF.Functions.Like(x.StoredFileName, "uploads/library/%"))
            .Select(x => new { x.Id, x.StoredFileName })
            .ToListAsync(ct);

        foreach (var row in rows)
        {
            var fileName = Path.GetFileName(row.StoredFileName.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(fileName))
                continue;

            var legacyPath = $"Photos/{fileName}";
            await db.LibraryDocuments.IgnoreQueryFilters()
                .Where(x => x.Id == row.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.StoredFileName, legacyPath),
                    ct);
        }
    }

    private static async Task NormalizeBankStatementAttachmentsAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var rows = await db.BankStatements.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Attachment != null && EF.Functions.Like(x.Attachment!, "uploads/%"))
            .Select(x => new { x.Id, x.Attachment })
            .ToListAsync(ct);

        if (rows.Count == 0)
            return;

        foreach (var row in rows)
        {
            var fileName = Path.GetFileName(row.Attachment!.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(fileName))
                continue;

            await db.BankStatements.IgnoreQueryFilters()
                .Where(x => x.Id == row.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.Attachment, fileName),
                    ct);
        }
    }

    private static void MoveUploadsAccountsBinariesToLegacyFolders(string wwwrootPath)
    {
        var uploadsRoot = Path.Combine(wwwrootPath, "uploads", "accounts");
        if (!Directory.Exists(uploadsRoot))
            return;

        var excelRoot = Path.Combine(wwwrootPath, "ExcelFiles");
        var photosRoot = Path.Combine(wwwrootPath, "Photos");
        Directory.CreateDirectory(excelRoot);
        Directory.CreateDirectory(photosRoot);

        foreach (var source in Directory.EnumerateFiles(uploadsRoot, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(source).ToLowerInvariant();
            var fileName = Path.GetFileName(source);
            var destRoot = ext is ".xls" or ".xlsx" ? excelRoot : ext is ".pdf" ? excelRoot : photosRoot;
            var dest = Path.Combine(destRoot, fileName);
            if (File.Exists(dest))
                continue;

            try
            {
                File.Copy(source, dest);
            }
            catch (IOException)
            {
                // Another process may hold the file; leave source in place — OpenAccountsFileAsync still searches uploads/accounts.
            }
        }
    }

    private static void MoveUploadsLibraryBinariesToPhotos(string wwwrootPath)
    {
        var uploadsRoot = Path.Combine(wwwrootPath, "uploads", "library");
        if (!Directory.Exists(uploadsRoot))
            return;

        var photosRoot = Path.Combine(wwwrootPath, "Photos");
        Directory.CreateDirectory(photosRoot);

        foreach (var source in Directory.EnumerateFiles(uploadsRoot, "*.*", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileName(source);
            var dest = Path.Combine(photosRoot, fileName);
            if (File.Exists(dest))
                continue;

            try
            {
                File.Copy(source, dest);
            }
            catch (IOException)
            {
            }
        }
    }
}