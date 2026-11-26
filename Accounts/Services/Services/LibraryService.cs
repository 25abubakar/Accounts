using System.Text.RegularExpressions;
using Accounts.Data;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class LibraryService(
    ApplicationDbContext db,
    ITenantService tenant,
    IWebHostEnvironment environment,
    IConfiguration configuration,
    IHttpClientFactory httpClientFactory) : ILibraryService
{
    public async Task<string?> ValidateHierarchyAsync(
        int typeId, int? subTypeId, int? categoryId, CancellationToken ct = default)
    {
        var type = await db.LibraryTypes.AsNoTracking()
            .Where(x => x.Id == typeId && x.ParentId == null && x.IsActive)
            .Select(x => new { x.LibraryCategoryId })
            .FirstOrDefaultAsync(ct);
        if (type == null) return "Select an active library type.";
        if (categoryId.HasValue && type.LibraryCategoryId != categoryId)
            return "The selected library type does not belong to the selected category.";
        if (subTypeId.HasValue && !await db.LibraryTypes.AsNoTracking()
                .AnyAsync(x => x.Id == subTypeId && x.ParentId == typeId && x.IsActive, ct))
            return "The selected library sub type does not belong to the selected type.";
        return null;
    }

    public async Task<IReadOnlyList<LibraryPickerItemDto>> SearchDocumentsAsync(
        string? search, int? typeId, int? subTypeId, int take, CancellationToken ct = default)
    {
        var query = db.LibraryDocuments.AsNoTracking()
            .Where(x => x.IsActive && x.AssetKind == "Document");
        if (typeId.HasValue) query = query.Where(x => x.LibraryTypeId == typeId.Value);
        if (subTypeId.HasValue) query = query.Where(x => x.LibrarySubTypeId == subTypeId.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Title.Contains(term) ||
                (x.DocumentReference != null && x.DocumentReference.Contains(term)) ||
                x.OriginalFileName.Contains(term));
        }
        return await query.OrderByDescending(x => x.CreatedOnUtc).Take(Math.Clamp(take, 1, 100))
            .Select(x => new LibraryPickerItemDto(
                x.Id, x.DocumentReference ?? ("Doc-" + x.Id), x.Title, x.LibraryTypeId,
                x.LibraryType == null ? string.Empty : x.LibraryType.Name,
                x.LibrarySubTypeId, x.LibrarySubType == null ? null : x.LibrarySubType.Name,
                x.OriginalFileName, x.ContentType, x.FileSizeBytes,
                "/api/library/documents/" + x.Id + "/download"))
            .ToListAsync(ct);
    }

    public async Task<LibraryHardCopyLocationDto?> GetHardCopyAsync(long documentId, CancellationToken ct = default)
    {
        var row = await db.LibraryHardCopyLocations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.LibraryDocumentId == documentId, ct);
        return row == null ? null : Map(row);
    }

    public async Task<LibraryHardCopyLocationDto> SaveHardCopyAsync(
        long documentId, SaveLibraryHardCopyLocationDto request, string? userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Store))
            throw new InvalidOperationException("Store is required.");
        if (request.ReturnedOn.HasValue && request.IssuedOn.HasValue && request.ReturnedOn < request.IssuedOn)
            throw new InvalidOperationException("Returned date cannot be earlier than issued date.");
        var document = await db.LibraryDocuments.AsNoTracking()
            .Where(x => x.Id == documentId && x.AssetKind == "Document")
            .Select(x => new { HardCopyRequired = x.LibraryType != null && x.LibraryType.IsHardCopyRequired })
            .FirstOrDefaultAsync(ct);
        if (document == null)
            throw new KeyNotFoundException("Library document not found.");
        if (!document.HardCopyRequired)
            throw new InvalidOperationException("The selected library type does not require hard-copy tracking.");

        var row = await db.LibraryHardCopyLocations.FirstOrDefaultAsync(x => x.LibraryDocumentId == documentId, ct);
        if (row == null)
        {
            row = new LibraryHardCopyLocation
            {
                TenantId = tenant.RequiredTenantId,
                LibraryDocumentId = documentId,
                CreatedByUserId = userId,
                CreatedOnUtc = DateTime.UtcNow
            };
            db.LibraryHardCopyLocations.Add(row);
        }
        else
        {
            row.UpdatedByUserId = userId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        row.Store = request.Store.Trim();
        row.Rack = Clean(request.Rack, 120);
        row.FolderReference = Clean(request.FolderReference, 120);
        row.PageNumber = Clean(request.PageNumber, 50);
        row.IssuedTo = Clean(request.IssuedTo, 200);
        row.IssuedOn = request.IssuedOn;
        row.ReturnedOn = request.ReturnedOn;
        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    public async Task DeleteHardCopyAsync(long documentId, CancellationToken ct = default)
    {
        var row = await db.LibraryHardCopyLocations.FirstOrDefaultAsync(x => x.LibraryDocumentId == documentId, ct)
            ?? throw new KeyNotFoundException("Hard-copy location not found.");
        db.LibraryHardCopyLocations.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<(string Path, string ContentType, string FileName)?> GetDocumentFileAsync(
        long documentId, bool activeOnly, string assetKind = "Document", CancellationToken ct = default)
    {
        var row = await db.LibraryDocuments.AsNoTracking()
            .Where(x => x.Id == documentId && x.TenantId == tenant.RequiredTenantId &&
                x.AssetKind == assetKind && (!activeOnly || x.IsActive))
            .Select(x => new
            {
                x.StoredFileName,
                x.ContentType,
                x.OriginalFileName,
                x.Title,
                x.CreatedOnUtc,
                x.DocumentReference,
            })
            .FirstOrDefaultAsync(ct);
        if (row == null) return null;
        var legacyDocPath = await db.LegacyTblDocuments.AsNoTracking()
            .Where(x => x.Id == documentId)
            .Select(x => x.DocPath)
            .FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(legacyDocPath))
        {
            var fromLegacyPath = await ResolveLibraryDocumentFileAsync(
                legacyDocPath,
                row.OriginalFileName,
                row.ContentType,
                row.CreatedOnUtc,
                row.Title,
                row.DocumentReference,
                ct);
            if (fromLegacyPath != null)
                return fromLegacyPath;
        }

        return await ResolveLibraryDocumentFileAsync(
            row.StoredFileName,
            row.OriginalFileName,
            row.ContentType,
            row.CreatedOnUtc,
            row.Title,
            row.DocumentReference,
            ct);
    }

    private async Task<(string Path, string ContentType, string FileName)?> ResolveLibraryDocumentFileAsync(
        string storedFileName,
        string? originalFileName,
        string? contentType,
        DateTime? createdOnUtc,
        string? title,
        string? documentReference,
        CancellationToken ct)
    {
        foreach (var candidate in BuildLibraryFileCandidates(storedFileName, documentReference))
        {
            var resolved = ResolveStoredFile(candidate, originalFileName, contentType, createdOnUtc, title);
            if (resolved != null && System.IO.File.Exists(resolved.Value.Path))
                return resolved;
        }

        if (!string.IsNullOrWhiteSpace(documentReference))
        {
            var legacyPath = await db.LegacyTblDocuments.AsNoTracking()
                .Where(x => x.DocRef == documentReference)
                .Select(x => x.DocPath)
                .FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(legacyPath))
            {
                foreach (var candidate in BuildLibraryFileCandidates(legacyPath, documentReference))
                {
                    var resolved = ResolveStoredFile(candidate, originalFileName, contentType, createdOnUtc, title);
                    if (resolved != null && System.IO.File.Exists(resolved.Value.Path))
                        return resolved;
                }
            }
        }

        return await TryCacheFromLtAccountPhotosAsync(storedFileName, originalFileName, contentType, ct);
    }

    /// <summary>
    /// Legacy LTAccount serves attachments from /Photos/{file}. When the new API host does not
    /// have the binary yet, pull it once from LTAccounts:BaseUrl and cache under wwwroot/Photos.
    /// </summary>
    private async Task<(string Path, string ContentType, string FileName)?> TryCacheFromLtAccountPhotosAsync(
        string storedFileName, string? originalFileName, string? contentType, CancellationToken ct)
    {
        var baseUrl = configuration["LTAccounts:BaseUrl"]?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;

        var fileName = Path.GetFileName(NormalizeStoredPath(storedFileName));
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        var wwwroot = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        var dest = Path.Combine(wwwroot, "Photos", fileName);
        if (System.IO.File.Exists(dest) && new FileInfo(dest).Length > 0)
            return (dest, ResolveContentType(contentType, dest), DownloadName(originalFileName, dest));

        try
        {
            var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromMinutes(2);
            var remoteNames = BuildLibraryFileCandidates(storedFileName, null)
                .Select(c => Path.GetFileName(NormalizeStoredPath(c)))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var guidMatch = Regex.Match(fileName, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
            if (guidMatch.Success)
            {
                var guid = guidMatch.Value;
                remoteNames.Add($"Posted_{guid}.PDF");
                remoteNames.Add($"Posted_{guid}.pdf");
            }

            foreach (var photoName in remoteNames)
            {
                var url = $"{baseUrl}/Photos/{Uri.EscapeDataString(photoName)}";
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) continue;

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                await using var remote = await response.Content.ReadAsStreamAsync(ct);
                await using (var local = System.IO.File.Create(dest))
                {
                    await remote.CopyToAsync(local, ct);
                }

                if (!System.IO.File.Exists(dest) || new FileInfo(dest).Length <= 0)
                {
                    if (System.IO.File.Exists(dest)) System.IO.File.Delete(dest);
                    continue;
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                return (dest, ResolveContentType(contentType ?? mediaType, dest), DownloadName(originalFileName, dest));
            }
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }

        return null;
    }

    private static IEnumerable<string> BuildLibraryFileCandidates(string? storedFileName, string? _)
    {
        if (string.IsNullOrWhiteSpace(storedFileName)) yield break;
        var trimmed = storedFileName.Trim().Replace('\\', '/');
        yield return trimmed;

        var fileName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(fileName)) yield break;

        if (!trimmed.Contains("Photos/", StringComparison.OrdinalIgnoreCase))
            yield return $"Photos/{fileName}";

        if (!trimmed.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(trimmed, fileName, StringComparison.OrdinalIgnoreCase))
            yield return fileName;
    }

    public async Task<(string Path, string ContentType, string FileName)?> ResolveStoredFileAsync(
        string storedFileName, string? originalFileName, string? contentType = null,
        DateTime? referenceUtc = null, CancellationToken ct = default)
    {
        foreach (var candidate in BuildLibraryFileCandidates(storedFileName, null))
        {
            var resolved = ResolveStoredFile(candidate, originalFileName, contentType, referenceUtc);
            if (resolved != null && System.IO.File.Exists(resolved.Value.Path))
                return resolved;
        }

        return null;
    }

    public Task<(string Path, string ContentType, string FileName)?> ResolveLegacyAttachmentAsync(
        string storedFileName, DateTime? referenceUtc = null, CancellationToken ct = default) =>
        ResolveLibraryDocumentFileAsync(
            storedFileName,
            storedFileName,
            null,
            referenceUtc,
            null,
            null,
            ct);

    private (string Path, string ContentType, string FileName)? ResolveStoredFile(
        string storedFileName, string? originalFileName, string? contentType, DateTime? referenceUtc,
        string? title = null)
    {
        // New rows keep a wwwroot-relative path (for example
        // uploads/library/2/file.pdf). Legacy rows can contain Photos/file.pdf,
        // App_Data paths, Windows separators, or only a filename.
        var storedRelative = NormalizeStoredPath(storedFileName);
        var storedName = Path.GetFileName(storedRelative);
        var originalName = Path.GetFileName((originalFileName ?? string.Empty).Replace('\\', '/'));
        var titleName = string.IsNullOrWhiteSpace(title)
            ? null
            : Path.GetFileName(title.Trim().Replace('\\', '/'));
        if (!string.IsNullOrWhiteSpace(titleName) && !titleName.Contains('.'))
            titleName = null;
        var candidateNames = new[] { storedName, originalName, titleName }
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidateNames.Length == 0) return null;

        var wwwroot = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        if (!Directory.Exists(wwwroot))
        {
            var candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot"));
            if (Directory.Exists(candidate)) wwwroot = candidate;
        }

        if (!string.IsNullOrWhiteSpace(storedRelative))
        {
            var directWebPath = SafeCombine(wwwroot, storedRelative);
            if (directWebPath != null && File.Exists(directWebPath))
                return (directWebPath, ResolveContentType(contentType, directWebPath),
                    DownloadName(originalFileName, directWebPath));
        }

        var roots = GetStorageRoots(wwwroot).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var primary = GetPrimaryStorageRoot();
        foreach (var root in new[] { primary, Path.Combine(primary, tenant.RequiredTenantId.ToString()) })
        {
            if (!Directory.Exists(root)) continue;
            var underRoot = SafeCombine(root, storedRelative);
            if (underRoot != null && File.Exists(underRoot))
                return (underRoot, ResolveContentType(contentType, underRoot), DownloadName(originalFileName, underRoot));
        }

        foreach (var name in candidateNames)
        {
            foreach (var root in roots)
            {
                var testPath = Path.Combine(root, name);
                if (File.Exists(testPath))
                    return (testPath, ResolveContentType(contentType, testPath), DownloadName(originalFileName, testPath));
            }
        }

        // Imported LTAccount documents were stored below different nested
        // folders over time. Search only configured/approved roots and only by
        // safe basenames; never trust a database path as an absolute path.
        foreach (var root in roots.Where(Directory.Exists))
        {
            foreach (var name in candidateNames)
            {
                try
                {
                    var match = Directory.EnumerateFiles(root, name, SearchOption.AllDirectories).FirstOrDefault();
                    if (match != null)
                        return (match, ResolveContentType(contentType, match), DownloadName(originalFileName, match));
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }

        foreach (var name in candidateNames)
        {
            var legacy = TryFindLegacyGuidSuffixedFile(roots, name, referenceUtc);
            if (legacy != null)
                return (legacy, ResolveContentType(contentType, legacy), DownloadName(originalFileName, legacy));
        }

        foreach (var name in candidateNames)
        {
            var tokenMatch = TryFindLegacyTokenMatch(roots, name, referenceUtc);
            if (tokenMatch != null)
                return (tokenMatch, ResolveContentType(contentType, tokenMatch), DownloadName(originalFileName, tokenMatch));
        }

        return null;
    }

    private static string? TryFindLegacyTokenMatch(IEnumerable<string> roots, string fileName, DateTime? referenceUtc)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(stem)) return null;
        var tokens = LegacyFileTokens(stem);
        if (tokens.Count < 2) return null;

        var patterns = BuildLegacyTokenSearchPatterns(tokens, Path.GetExtension(fileName));
        string? best = null;
        var bestDistance = double.MaxValue;
        var bestScore = 0;
        foreach (var root in roots.Where(Directory.Exists))
        {
            foreach (var pattern in patterns)
            {
                try
                {
                    foreach (var path in Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories))
                    {
                        var score = LegacyTokenScore(Path.GetFileNameWithoutExtension(path), tokens);
                        if (score < tokens.Count) continue;
                        var distance = LegacyMatchDistance(path, referenceUtc, Path.GetExtension(fileName));
                        if (score > bestScore || (score == bestScore && distance < bestDistance))
                        {
                            best = path;
                            bestDistance = distance;
                            bestScore = score;
                        }
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }

        return bestScore >= tokens.Count ? best : null;
    }

    private static IEnumerable<string> BuildLegacyTokenSearchPatterns(IReadOnlyList<string> tokens, string? extension)
    {
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(extension)) extensions.Add(extension);
        foreach (var legacy in LegacyDocumentExtensions) extensions.Add(legacy);

        foreach (var ext in extensions)
        {
            if (tokens.Count >= 2)
                yield return $"*{tokens[^2]}*{tokens[^1]}*{ext}";
            if (tokens.Count >= 3)
                yield return $"*{tokens[0]}*{tokens[^1]}*{ext}";
            yield return $"*{tokens[0]}*{ext}";
        }
    }

    private static List<string> LegacyFileTokens(string stem)
    {
        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "and", "the", "for", "of", "a", "an", "to", "in", "on", "at"
        };
        return stem
            .Replace("F 11", "F-11", StringComparison.OrdinalIgnoreCase)
            .Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Length >= 2 && !stopWords.Contains(token))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int LegacyTokenScore(string fileStem, IReadOnlyList<string> tokens)
    {
        var normalized = fileStem.Replace("F 11", "F-11", StringComparison.OrdinalIgnoreCase);
        var score = 0;
        foreach (var token in tokens)
        {
            if (normalized.Contains(token, StringComparison.OrdinalIgnoreCase))
                score++;
        }

        return score;
    }

    private static readonly HashSet<string> LegacyDocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tif", ".tiff"
    };

    private static readonly Regex TrailingDateToken = new(@"\s+\d{5,8}$", RegexOptions.Compiled);

    private static IEnumerable<string> ExpandLegacyStems(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem)) yield break;
        var queue = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void enqueue(string value)
        {
            value = value.Trim();
            if (string.IsNullOrWhiteSpace(value) || !seen.Add(value)) return;
            queue.Enqueue(value);
        }

        enqueue(stem);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            yield return current;

            var withoutDate = TrailingDateToken.Replace(current, string.Empty).TrimEnd();
            if (withoutDate.Length >= 3) enqueue(withoutDate);

            var lastSpace = current.LastIndexOf(' ');
            if (lastSpace > 0)
            {
                var shorter = current[..lastSpace].TrimEnd();
                if (shorter.Length >= 3) enqueue(shorter);
            }
        }
    }

    private static string? TryFindLegacyGuidSuffixedFile(IEnumerable<string> roots, string fileName, DateTime? referenceUtc)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(stem)) return null;
        var expectedExtension = Path.GetExtension(fileName);

        string? best = null;
        var bestDistance = double.MaxValue;
        foreach (var searchStem in ExpandLegacyStems(stem))
        {
            foreach (var root in roots.Where(Directory.Exists))
            {
                try
                {
                    foreach (var path in Directory.EnumerateFiles(root, searchStem + "_*", SearchOption.AllDirectories))
                    {
                        var extension = Path.GetExtension(path);
                        if (!LegacyDocumentExtensions.Contains(extension)) continue;
                        var candidate = Path.GetFileName(path);
                        if (!IsLegacyGuidSuffixedName(candidate, searchStem)) continue;
                        var distance = LegacyMatchDistance(path, referenceUtc, expectedExtension);
                        if (distance < bestDistance)
                        {
                            best = path;
                            bestDistance = distance;
                        }
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }

        return best;
    }

    private static double LegacyMatchDistance(string path, DateTime? referenceUtc, string? expectedExtension)
    {
        var timeDistance = referenceUtc.HasValue
            ? Math.Abs((File.GetLastWriteTimeUtc(path) - referenceUtc.Value).TotalSeconds)
            : -File.GetLastWriteTimeUtc(path).Ticks;
        var extensionPenalty = string.IsNullOrWhiteSpace(expectedExtension) ||
                               Path.GetExtension(path).Equals(expectedExtension, StringComparison.OrdinalIgnoreCase)
            ? 0
            : 86_400.0;
        return timeDistance + extensionPenalty;
    }

    private static bool IsLegacyGuidSuffixedName(string fileName, string expectedStem)
    {
        var nameStem = Path.GetFileNameWithoutExtension(fileName);
        if (nameStem.Equals(expectedStem, StringComparison.OrdinalIgnoreCase)) return true;
        if (!nameStem.StartsWith(expectedStem + "_", StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = nameStem[(expectedStem.Length + 1)..];
        return Guid.TryParse(suffix, out _) || (suffix.Length == 32 && suffix.All(static c => Uri.IsHexDigit(c)));
    }

    public Task<bool> HasRoznamchaLinksAsync(long documentId, CancellationToken ct = default) =>
        db.RoznamchaLibraryDocuments.AsNoTracking().AnyAsync(x => x.LibraryDocumentId == documentId, ct);

    private static LibraryHardCopyLocationDto Map(LibraryHardCopyLocation x) =>
        new(x.Id, x.LibraryDocumentId, x.Store, x.Rack, x.FolderReference, x.PageNumber,
            x.IssuedTo, x.IssuedOn, x.ReturnedOn, x.CreatedOnUtc, x.UpdatedOnUtc);

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];

    private string GetPrimaryStorageRoot()
    {
        var configured = configuration["LibraryStorage:RootPath"]?.Trim();
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(environment.ContentRootPath, "App_Data", "library")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured));
    }

    private IEnumerable<string> GetStorageRoots(string wwwroot)
    {
        var primary = GetPrimaryStorageRoot();
        yield return Path.Combine(primary, tenant.RequiredTenantId.ToString());
        yield return primary;

        var appData = Path.Combine(environment.ContentRootPath, "App_Data", "library");
        yield return Path.Combine(appData, tenant.RequiredTenantId.ToString());
        yield return appData;

        foreach (var sub in new[] { "Photos", "EmailDocuments", "uploads", "ExcelFiles", "" })
            yield return string.IsNullOrEmpty(sub) ? wwwroot : Path.Combine(wwwroot, sub);

        foreach (var item in configuration.GetSection("LibraryStorage:LegacyRoots").GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(item.Value))
                yield return Path.GetFullPath(Environment.ExpandEnvironmentVariables(item.Value));
        }
    }

    private static string DownloadName(string? originalName, string path) =>
        string.IsNullOrWhiteSpace(originalName) ? Path.GetFileName(path) : Path.GetFileName(originalName);

    private static string NormalizeStoredPath(string? value)
    {
        var normalized = (value ?? string.Empty).Replace('\\', '/').Trim().TrimStart('/');
        var wwwrootAt = normalized.LastIndexOf("wwwroot/", StringComparison.OrdinalIgnoreCase);
        if (wwwrootAt >= 0) normalized = normalized[(wwwrootAt + "wwwroot/".Length)..];
        if (Path.IsPathRooted(normalized) ||
            normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(x => x == ".."))
            return Path.GetFileName(normalized);
        return normalized;
    }

    private static string? SafeCombine(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        var rootFull = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static string ResolveContentType(string? storedContentType, string path)
    {
        if (!string.IsNullOrWhiteSpace(storedContentType) &&
            !storedContentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return storedContentType;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".txt" => "text/plain",
            ".csv" => "text/csv",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            _ => "application/octet-stream"
        };
    }
}
