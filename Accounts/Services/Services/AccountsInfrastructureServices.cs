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

    public async Task<string> DocumentReferenceAsync(int tenantId, CancellationToken ct = default)
    {
        var prefix = await TenantPrefixAsync(tenantId, ct);
        var next = await db.AccountsEntryDocuments.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId, ct) + 1;
        return $"{prefix}-DOC-{next:00000}";
    }

    private async Task<string> JournalReferenceAsync(int tenantId, string marker, CancellationToken ct)
    {
        var prefix = JournalTenantPrefix(await TenantPrefixAsync(tenantId, ct));
        var starts = $"{prefix}{marker}-";
        var typeId = marker == "DB" ? 1 : 2;
        var refs = await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Ref != null && x.RoznamchaTypeId == typeId)
            .Select(x => x.Ref!)
            .ToListAsync(ct);
        return ContinueJournalReference(refs, starts, marker);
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

    public async Task<StoredFileDto> SaveAccountsFileAsync(int tenantId, IFormFile file, CancellationToken ct = default)
    {
        if (file.Length <= 0) throw new InvalidOperationException("The uploaded file is empty.");
        if (file.Length > MaxBytes) throw new InvalidOperationException("The uploaded file cannot exceed 10 MB.");
        var extension = Path.GetExtension(file.FileName);
        if (!AllowedExtensions.Contains(extension)) throw new InvalidOperationException("This file type is not allowed.");

        var safeName = $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
        var relative = Path.Combine("uploads", "accounts", tenantId.ToString(), safeName).Replace('\\', '/');
        var root = Path.Combine(GetWebRootPath(), "uploads", "accounts", tenantId.ToString());
        Directory.CreateDirectory(root);
        var absolute = Path.Combine(root, safeName);
        await using var output = File.Create(absolute);
        await file.CopyToAsync(output, ct);
        return new StoredFileDto
        {
            FileName = Path.GetFileName(file.FileName),
            StoredPath = relative,
            ContentType = file.ContentType,
            FileSizeBytes = file.Length
        };
    }

    public Task DeleteAccountsFileAsync(string storedPath, CancellationToken ct = default)
    {
        var absolute = Resolve(storedPath);
        if (File.Exists(absolute)) File.Delete(absolute);
        return Task.CompletedTask;
    }

    public Task<(Stream Stream, string ContentType, string FileName)?> OpenAccountsFileAsync(string storedPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return Task.FromResult<(Stream, string, string)?>(null);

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
