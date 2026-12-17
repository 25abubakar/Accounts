using System.Security.Claims;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Accounts.Services.Services;

public sealed class CurrentUserService(ITenantService tenant, IHttpContextAccessor accessor) : ICurrentUserService
{
    public int TenantId => tenant.RequiredTenantId;
    public string? UserId => accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
}

public sealed class ReferenceGeneratorService(ApplicationDbContext db) : IReferenceGeneratorService
{
    public async Task<string> AccountReferenceAsync(int tenantId, CancellationToken ct = default)
    {
        var prefix = await TenantPrefixAsync(tenantId, ct);
        var values = await db.AccountsChartAccounts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.AccountReference != null)
            .Select(x => x.AccountReference!)
            .ToListAsync(ct);
        return $"{prefix}-Acct-{NextNumericSuffix(values)}";
    }

    public async Task<string> MainAccountCodeAsync(int tenantId, string categoryCode, CancellationToken ct = default)
    {
        var prefix = categoryCode.Trim().ToUpperInvariant();
        var codes = await db.AccountsChartAccounts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ParentId == null && x.AccountCode != null && x.AccountCode.StartsWith(prefix + "-"))
            .Select(x => x.AccountCode!)
            .ToListAsync(ct);
        return $"{prefix}-{NextNumericSuffix(codes)}";
    }

    public async Task<string> SubAccountCodeAsync(int tenantId, int parentId, string parentCode, CancellationToken ct = default)
    {
        var codes = await db.AccountsChartAccounts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ParentId == parentId && x.AccountCode != null)
            .Select(x => x.AccountCode!)
            .ToListAsync(ct);
        return $"{parentCode}/{NextNumericSuffix(codes)}";
    }

    public Task<string> AccountNumberAsync(int tenantId, string accountCode, CancellationToken ct = default) =>
        Task.FromResult($"{accountCode}-0001");

    public Task<string> PaymentReferenceAsync(int tenantId, CancellationToken ct = default) =>
        JournalReferenceAsync(tenantId, "DB", ct);

    public Task<string> ReceiptReferenceAsync(int tenantId, CancellationToken ct = default) =>
        JournalReferenceAsync(tenantId, "CR", ct);

    public async Task<string> AllocateReceiptReferenceAsync(int tenantId, CancellationToken ct = default) =>
        await AllocateJournalReferenceAsync(tenantId, "CR", ct);

    public async Task<string> AllocatePaymentReferenceAsync(int tenantId, CancellationToken ct = default) =>
        await AllocateJournalReferenceAsync(tenantId, "DB", ct);

    public async Task<string> DocumentReferenceAsync(int tenantId, CancellationToken ct = default)
    {
        var prefix = await TenantPrefixAsync(tenantId, ct);
        var next = await db.AccountsEntryDocuments.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId, ct) + 1;
        return $"{prefix}-DOC-{next:00000}";
    }

    public async Task<IReadOnlyList<string>> AllocateBankStatementReferencesAsync(int tenantId, int count, CancellationToken ct = default)
    {
        if (count <= 0)
            return [];

        var seriesPrefix = await BankStatementSeriesPrefixAsync(tenantId, ct);
        var refs = await db.BankStatements.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReferenceNumber != null)
            .Select(x => x.ReferenceNumber!)
            .ToListAsync(ct);
        var next = NextBankStatementNumber(refs, seriesPrefix);
        var allocated = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            allocated.Add($"{seriesPrefix}{next}");
            next++;
        }

        return allocated;
    }

    public async Task<string> BankStatementSeriesPrefixAsync(int tenantId, CancellationToken ct = default)
    {
        var orgPrefix = JournalTenantPrefix(await TenantPrefixAsync(tenantId, ct));
        return $"{orgPrefix}-ST-";
    }

    public static long NextBankStatementNumber(IEnumerable<string> references, string seriesPrefix)
    {
        long maximum = 0;
        foreach (var reference in references)
        {
            if (string.IsNullOrWhiteSpace(reference))
                continue;
            var value = reference.Trim();
            if (!value.StartsWith(seriesPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var suffix = value[seriesPrefix.Length..];
            if (suffix.Length == 0 || !suffix.All(char.IsAsciiDigit))
                continue;
            if (long.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > maximum)
                maximum = number;
        }

        return maximum + 1;
    }

    private async Task<string> AllocateJournalReferenceAsync(int tenantId, string marker, CancellationToken ct)
    {
        var prefix = JournalTenantPrefix(await TenantPrefixAsync(tenantId, ct));
        var seriesPrefix = $"{prefix}{marker}-";
        var typeId = marker == "DB" ? 1 : 2;
        var refs = await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Ref != null && x.RoznamchaTypeId == typeId)
            .Select(x => x.Ref!)
            .ToListAsync(ct);

        const int maxAttempts = 32;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var candidate = ContinueJournalReference(refs, seriesPrefix, marker);
            var taken = await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.Ref == candidate, ct);
            if (!taken)
                return candidate;
            refs.Add(candidate);
        }

        throw new InvalidOperationException("Could not allocate a unique journal reference. Please retry.");
    }

    private async Task<string> JournalReferenceAsync(int tenantId, string marker, CancellationToken ct)
    {
        var prefix = JournalTenantPrefix(await TenantPrefixAsync(tenantId, ct));
        var seriesPrefix = $"{prefix}{marker}-";
        var typeId = marker == "DB" ? 1 : 2;
        var refs = await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Ref != null && x.RoznamchaTypeId == typeId)
            .Select(x => x.Ref!)
            .ToListAsync(ct);
        return ContinueJournalReference(refs, seriesPrefix, marker);
    }

    public static string ContinueJournalReference(IEnumerable<string> references, string defaultPrefix, string marker)
    {
        long maximum = 0;
        var width = 5;
        foreach (var reference in references)
        {
            var value = reference.Trim();
            var separator = value.LastIndexOf('-');
            if (separator <= 0) continue;
            var series = value[..separator];
            var suffix = value[(separator + 1)..];
            // Imported rows can contain a reference from the opposite journal.
            // Never allow a CR reference to advance DB numbering, or vice versa.
            if (!series.EndsWith(marker, StringComparison.OrdinalIgnoreCase) ||
                suffix.Length == 0 || !suffix.All(char.IsAsciiDigit) ||
                !long.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= maximum)
                continue;
            maximum = number;
            width = suffix.Length;
        }
        // Continue the number across imported/older aliases, but always emit the
        // owner-confirmed journal prefix. Existing records are never rewritten.
        return defaultPrefix + checked(maximum + 1).ToString("D" + width, CultureInfo.InvariantCulture);
    }

    public static string JournalTenantPrefix(string tenantCode) => tenantCode.Trim().ToUpperInvariant() switch
    {
        "SAA" or "SAASC" => "SA",
        var code => code
    };

    private async Task<string> TenantPrefixAsync(int tenantId, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking()
            .Where(x => x.Id == tenantId)
            .Select(x => new { x.TenantCode, x.TenantName })
            .SingleAsync(ct);
        if (!string.IsNullOrWhiteSpace(tenant.TenantCode))
            return tenant.TenantCode.Trim().ToUpperInvariant();
        return BuildPrefix(tenant.TenantName);
    }

    public static string BuildPrefix(string? organizationName)
    {
        var words = (organizationName ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length == 0 ? "ORG" : string.Concat(words.Select(x => char.ToUpperInvariant(x[0])));
    }

    public static int NextNumericSuffix(IEnumerable<string> values)
    {
        var max = 0;
        foreach (var value in values)
        {
            var tail = value[(Math.Max(value.LastIndexOf('-'), value.LastIndexOf('/')) + 1)..];
            if (int.TryParse(tail, out var number) && number > max) max = number;
        }
        return max + 1;
    }
}

public sealed class AccountsFileStorageService(IWebHostEnvironment environment) : IFileStorageService
{
    private const long MaxBytes = 10 * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".png", ".jpg", ".jpeg", ".webp", ".doc", ".docx", ".xls", ".xlsx"
    };

    public async Task<StoredFileDto> SaveAccountsFileAsync(
        int tenantId,
        IFormFile file,
        AccountsLegacyWwwrootFolder folder,
        CancellationToken ct = default)
    {
        _ = tenantId;
        if (file.Length <= 0) throw new InvalidOperationException("The uploaded file is empty.");
        if (file.Length > MaxBytes) throw new InvalidOperationException("The uploaded file cannot exceed 10 MB.");
        var extension = Path.GetExtension(file.FileName);
        if (!AllowedExtensions.Contains(extension)) throw new InvalidOperationException("This file type is not allowed.");

        var safeName = $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
        var folderName = folder == AccountsLegacyWwwrootFolder.ExcelFiles ? "ExcelFiles" : "Photos";
        var root = Path.Combine(GetWebRootPath(), folderName);
        Directory.CreateDirectory(root);
        var absolute = Path.Combine(root, safeName);
        await using var output = File.Create(absolute);
        await file.CopyToAsync(output, ct);

        // Legacy LTAccount: bank PDFs/Excel use a bare filename; documents use Photos/{file}.
        var storedPath = folder == AccountsLegacyWwwrootFolder.ExcelFiles
            ? safeName
            : $"{folderName}/{safeName}".Replace('\\', '/');

        return new StoredFileDto
        {
            FileName = Path.GetFileName(file.FileName),
            StoredPath = storedPath,
            ContentType = file.ContentType,
            FileSizeBytes = file.Length
        };
    }

    public Task DeleteAccountsFileAsync(string storedPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return Task.CompletedTask;
        var wwwroot = GetWebRootPath();
        foreach (var path in EnumerateLegacyPhysicalCandidates(wwwroot, storedPath))
        {
            if (File.Exists(path))
                File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private static IEnumerable<string> EnumerateLegacyPhysicalCandidates(string wwwroot, string storedPath)
    {
        var normalized = storedPath.Replace('\\', '/').Trim().TrimStart('/');
        if (normalized.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["wwwroot/".Length..];

        yield return Path.Combine(wwwroot, normalized.Replace('/', Path.DirectorySeparatorChar));

        var fileName = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(fileName)) yield break;

        yield return Path.Combine(wwwroot, "ExcelFiles", fileName);
        yield return Path.Combine(wwwroot, "Photos", fileName);

        var uploadsAccounts = Path.Combine(wwwroot, "uploads", "accounts");
        if (Directory.Exists(uploadsAccounts))
        {
            foreach (var nested in Directory.EnumerateFiles(uploadsAccounts, fileName, SearchOption.AllDirectories))
                yield return nested;
        }
    }

    public Task<(Stream Stream, string ContentType, string FileName)?> OpenAccountsFileAsync(string storedPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return Task.FromResult<(Stream, string, string)?>(null);

        // Legacy bank statement PDFs are often stored as a bare filename or ExcelFiles\name.pdf.
        var normalizedStoredPath = storedPath.Replace('\\', '/').Trim().TrimStart('~', '/');
        if (normalizedStoredPath.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
            normalizedStoredPath = normalizedStoredPath["wwwroot/".Length..];
        if (normalizedStoredPath.StartsWith("ExcelFiles/", StringComparison.OrdinalIgnoreCase))
            normalizedStoredPath = normalizedStoredPath["ExcelFiles/".Length..];

        var statementFileName = Path.GetFileName(normalizedStoredPath);
        if (!string.IsNullOrWhiteSpace(statementFileName))
        {
            var excelRoot = Path.Combine(GetWebRootPath(), "ExcelFiles");
            var excelCandidate = Path.Combine(excelRoot, statementFileName);
            if (File.Exists(excelCandidate))
            {
                var stream = (Stream)File.OpenRead(excelCandidate);
                return Task.FromResult<(Stream, string, string)?>(
                    new(stream, GetContentType(excelCandidate), statementFileName));
            }

            var photosRoot = Path.Combine(GetWebRootPath(), "Photos");
            var photosCandidate = Path.Combine(photosRoot, statementFileName);
            if (File.Exists(photosCandidate))
            {
                var stream = (Stream)File.OpenRead(photosCandidate);
                return Task.FromResult<(Stream, string, string)?>(
                    new(stream, GetContentType(photosCandidate), statementFileName));
            }
        }

        // 1. Try App_Data
        try
        {
            var absolute = Resolve(storedPath);
            if (File.Exists(absolute))
            {
                var stream = (Stream)File.OpenRead(absolute);
                return Task.FromResult<(Stream, string, string)?>(new(stream, GetContentType(absolute), Path.GetFileName(absolute)));
            }
        }
        catch
        {
            // If storedPath has a custom format outside App_Data (e.g. Photos/...), fallback below
        }

        // 2. Try wwwroot
        var wwwroot = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        if (!Directory.Exists(wwwroot))
        {
            var candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot"));
            if (Directory.Exists(candidate)) wwwroot = candidate;
        }

        var normalized = storedPath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var directWwwroot = Path.Combine(wwwroot, normalized);
        if (File.Exists(directWwwroot))
        {
            var stream = (Stream)File.OpenRead(directWwwroot);
            return Task.FromResult<(Stream, string, string)?>(new(stream, GetContentType(directWwwroot), Path.GetFileName(directWwwroot)));
        }

        if (!normalized.Contains("Photos", StringComparison.OrdinalIgnoreCase))
        {
            var photosDirect = Path.Combine(wwwroot, "Photos", normalized);
            if (File.Exists(photosDirect))
            {
                var stream = (Stream)File.OpenRead(photosDirect);
                return Task.FromResult<(Stream, string, string)?>(new(stream, GetContentType(photosDirect), Path.GetFileName(photosDirect)));
            }
        }

        var safeName = Path.GetFileName(storedPath);
        foreach (var sub in new[] { "Photos", "EmailDocuments", "uploads", "ExcelFiles", "chat-uploads" })
        {
            var candidate = Path.Combine(wwwroot, sub, safeName);
            if (File.Exists(candidate))
            {
                var stream = (Stream)File.OpenRead(candidate);
                return Task.FromResult<(Stream, string, string)?>(new(stream, GetContentType(candidate), safeName));
            }
        }

        foreach (var uploadsLeaf in new[] { "accounts", "library" })
        {
            var uploadsRoot = Path.Combine(wwwroot, "uploads", uploadsLeaf);
            if (string.IsNullOrWhiteSpace(safeName) || !Directory.Exists(uploadsRoot))
                continue;

            foreach (var nested in Directory.EnumerateFiles(uploadsRoot, safeName, SearchOption.AllDirectories))
            {
                var stream = (Stream)File.OpenRead(nested);
                return Task.FromResult<(Stream, string, string)?>(
                    new(stream, GetContentType(nested), safeName));
            }
        }

        return Task.FromResult<(Stream, string, string)?>(null);
    }

    private static string GetContentType(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".xls" => "application/vnd.ms-excel",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".doc" => "application/msword",
            _ => "application/octet-stream"
        };
    }

    private string Resolve(string storedPath)
    {
        var normalized = storedPath.Replace('\\', '/').TrimStart('/');
        if (normalized.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["wwwroot/".Length..];
        if (normalized.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase))
        {
            var webRoot = Path.GetFullPath(GetWebRootPath());
            var webFile = Path.GetFullPath(Path.Combine(webRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!webFile.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Invalid stored file path.");
            return webFile;
        }

        var root = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "App_Data"));
        var full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid stored file path.");
        return full;
    }

    private string GetWebRootPath()
    {
        var root = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        Directory.CreateDirectory(root);
        return root;
    }
}
