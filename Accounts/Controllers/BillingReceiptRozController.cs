using System.Security.Claims;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Idempotency;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Accounts.Services.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Controllers;

[ApiController]
[Authorize]
[Route("api/billing/receipt-roz")]
public sealed class BillingReceiptRozController : ControllerBase
{
    private const string MenuRoute = "/billing/receipt-roz";
    private readonly ApplicationDbContext _db;
    private readonly ITenantService _tenant;
    private readonly TenantPermissionService _tenantPermissions;
    private readonly RbacService _rbac;
    private readonly IBillingService _billing;
    private readonly IFileStorageService _files;
    private readonly IReferenceGeneratorService _references;
    private readonly ILibraryService _library;
    private readonly IRoznamchaService _roznamcha;

    public BillingReceiptRozController(
        ApplicationDbContext db,
        ITenantService tenant,
        TenantPermissionService tenantPermissions,
        RbacService rbac,
        IBillingService billing,
        IFileStorageService files,
        IReferenceGeneratorService references,
        ILibraryService library,
        IRoznamchaService roznamcha)
    {
        _db = db;
        _tenant = tenant;
        _tenantPermissions = tenantPermissions;
        _rbac = rbac;
        _billing = billing;
        _files = files;
        _references = references;
        _library = library;
        _roznamcha = roznamcha;
    }

    private string? UserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    private async Task<bool> HasActionAsync(string action, CancellationToken ct)
    {
        if (TenantPermissionService.IsSuperAdmin(User)) return true;
        var routes = new[] { MenuRoute };
        if (TenantPermissionService.IsTenantAdmin(User))
            return await _tenantPermissions.HasMenuRouteAsync(User, routes, action, ct);
        if (!_tenant.TenantId.HasValue) return false;
        var userId = UserId();
        if (string.IsNullOrWhiteSpace(userId)) return false;
        var staffId = await _db.Persons.AsNoTracking()
            .Where(x => x.IdentityUserId == userId && x.Staff != null)
            .Select(x => (Guid?)x.Staff!.StaffId)
            .FirstOrDefaultAsync(ct);
        if (!staffId.HasValue) return false;
        var menuIds = await _db.Menus.AsNoTracking()
            .Where(x => x.IsActive && routes.Contains(x.Route))
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (menuIds.Count == 0) return false;
        var normalized = action.Trim().ToUpperInvariant();
        foreach (var menuId in menuIds)
        {
            if (normalized == "VIEW" && await _rbac.HasAccessAsync(staffId.Value, $"MENU_{menuId}"))
                return true;
            if (await _rbac.HasAccessAsync(staffId.Value, $"MENU_{menuId}_{normalized}"))
                return true;
        }
        return false;
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("VIEW", ct))
            return Forbid();

        var rows = await _billing.ListBillingReceiptRozAsync(_tenant.RequiredTenantId, dateFrom, dateTo, ct);
        return Ok(rows);
    }

    [HttpGet("lookups")]
    public async Task<IActionResult> Lookups(CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("VIEW", ct))
            return Forbid();

        var tenantId = _tenant.RequiredTenantId;
        var billingCategoryId = await BillingCategoryResolver.ResolveBillingCategoryIdAsync(_db, tenantId, ct);
        if (!billingCategoryId.HasValue)
            return Ok(new { categories = Array.Empty<object>(), accounts = Array.Empty<object>(), statuses = Array.Empty<object>(), billingEnabled = false });

        var categories = await _db.AccountsCategories.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && x.Id == billingCategoryId.Value)
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.Code })
            .ToListAsync(ct);

        var accounts = await _db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && x.CategoryId == billingCategoryId.Value)
            .OrderBy(x => x.AccountName)
            .Select(x => new { x.Id, x.AccountName, x.AccountNumber, x.CategoryId })
            .ToListAsync(ct);

        var statuses = await RoznamchaStatusCatalog.Query(_db, "Receipt")
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.ColorCode, x.FontColor })
            .ToListAsync(ct);

        return Ok(new { categories, accounts, statuses });
    }

    [HttpPost("settle")]
    [Idempotent]
    public async Task<IActionResult> Settle([FromBody] BillingSettleRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();
        if (!await BillingCategoryResolver.IsBillingRozEnabledAsync(_db, _tenant.RequiredTenantId, ct))
            return BadRequest(new { message = "Billing Receipt (ROZ) is not configured for this company." });

        var pin = await ProcessWorkflowPinRules.CheckAsync(
            _db, _tenant.RequiredTenantId, UserId(), "RECEIPT_ROZ", "SETTLE", request.PinCode, "Receipt Roz SETTLE", ct);
        if (!pin.Allowed)
            return StatusCode(pin.StatusCode, new { success = false, message = pin.Message });

        var count = await _billing.SettleReceiptRozAsync(_tenant.RequiredTenantId, request, UserId(), ct);
        return Ok(new { success = true, count, message = $"{count} entry(ies) settled successfully." });
    }

    [HttpPost("unsettle")]
    [Idempotent]
    public async Task<IActionResult> Unsettle([FromBody] List<long> ids, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        var count = await _billing.UnsettleReceiptRozAsync(_tenant.RequiredTenantId, ids, UserId(), ct);
        return Ok(new { success = true, count, message = $"{count} entry(ies) unsettled successfully." });
    }

    [HttpPatch("{id:long}/bank-ref")]
    [Idempotent]
    public async Task<IActionResult> UpdateBankRef(long id, [FromBody] BillingBankRefUpdateRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        try
        {
            var ok = await _billing.UpdateBankRefAsync(_tenant.RequiredTenantId, id, request.BankLtRef, request.Comments, UserId(), ct);
            return ok ? Ok(new { success = true, message = "Bank reference updated." }) : NotFound(new { success = false, message = "Entry was not found." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPut("{id:long}/status")]
    public async Task<IActionResult> UpdateStatus(long id, [FromBody] BillingStatusUpdateRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        var statusCode = await RoznamchaStatusCatalog.Query(_db, "Receipt")
            .Where(status => status.Id == request.StatusId)
            .Select(status => status.Code)
            .FirstOrDefaultAsync(ct);
        var action = RozWorkflowAccess.StatusAction(statusCode);
        if (action != null)
        {
            var pin = await ProcessWorkflowPinRules.CheckAsync(
                _db, _tenant.RequiredTenantId, UserId(), "RECEIPT_ROZ", action, request.PinCode, $"Receipt Roz {action}", ct);
            if (!pin.Allowed)
                return StatusCode(pin.StatusCode, new { success = false, message = pin.Message });
        }

        var ok = await _billing.UpdateStatusAsync(_tenant.RequiredTenantId, id, request.StatusId, request.Remarks, UserId(), ct);
        return ok ? Ok(new { success = true, message = "Status updated." }) : NotFound(new { success = false, message = "Entry was not found." });
    }

    [HttpPost("transfer-account")]
    [Idempotent]
    public async Task<IActionResult> TransferAccount([FromBody] BillingTransferAccountRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        var ok = await _billing.TransferAccountAsync(_tenant.RequiredTenantId, request.Id, request.TransferAccountId, UserId(), ct);
        return ok ? Ok(new { success = true, message = "Account transferred successfully." }) : NotFound(new { success = false, message = "Entry was not found." });
    }

    [HttpPost("{id:long}/process-log")]
    [Idempotent]
    public async Task<IActionResult> AddProcessLog(long id, [FromBody] BillingProcessLogRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        request.EntryId = id;
        var ok = await _billing.AddProcessLogAsync(_tenant.RequiredTenantId, request, UserId(), ct);
        return ok ? Ok(new { success = true, message = "Process log saved." }) : NotFound(new { success = false, message = "Entry was not found." });
    }

  private const int BillingReceiptDocumentProcessId = 20;

    [HttpGet("document-process")]
    public async Task<IActionResult> ListDocumentProcess([FromQuery] string entryRef, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("VIEW", ct))
            return Forbid();
        if (string.IsNullOrWhiteSpace(entryRef))
            return BadRequest(new { message = "entryRef is required." });

        var tenantId = _tenant.RequiredTenantId;
        var rows = await _db.BillingDocumentProcesses.AsNoTracking()
            .Where(x => x.EntryRef == entryRef.Trim())
            .OrderBy(x => x.Id)
            .Select(x => new BillingDocumentProcessRowDto
            {
                Id = x.Id,
                EntryRef = x.EntryRef,
                D_Ref = x.D_Ref,
                Attachment = x.Attachment,
                AttachmentPath = x.AttachmentPath,
                Remarks = x.Remarks,
                CreatedDate = x.CreatedDate,
            })
            .ToListAsync(ct);

        return Ok(rows);
    }

    [HttpPost("document-process")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> CreateDocumentProcess(
        [FromForm] BillingDocumentProcessSaveRequest request,
        [FromForm] IFormFile? file,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        var entryRef = request.EntryRef?.Trim();
        if (string.IsNullOrWhiteSpace(entryRef))
            return BadRequest(new { message = "entryRef is required." });

        var tenantId = _tenant.RequiredTenantId;
        var entry = await _db.RoznamchaEntries.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Ref == entryRef, ct);
        if (entry == null)
            return NotFound(new { message = "Receipt entry was not found for this reference." });

        string? storedFileName = null;
        if (file is { Length: > 0 })
        {
            var stored = await _files.SaveAccountsFileAsync(tenantId, file, AccountsLegacyWwwrootFolder.Photos, ct);
            storedFileName = stored.FileName;
        }

        var last = await _db.BillingDocumentProcesses.AsNoTracking()
            .Where(x => x.EntryRef == entryRef)
            .OrderByDescending(x => x.Id)
            .Select(x => x.D_Ref)
            .FirstOrDefaultAsync(ct);

        var dRef = BuildNextDocumentRef(entryRef, last);
        var row = new BillingDocumentProcess
        {
            TenantId = tenantId,
            EntryRef = entryRef,
            EntryId = request.EntryId.HasValue ? (int?)request.EntryId.Value : (int?)entry.Id,
            ProcessId = BillingReceiptDocumentProcessId,
            D_Ref = dRef,
            Attachment = storedFileName ?? entry.Attachment,
            AttachmentPath = storedFileName ?? entry.Attachment,
            Remarks = request.Remarks?.Trim(),
            CreatedDate = DateTime.UtcNow,
        };
        _db.BillingDocumentProcesses.Add(row);
        await _db.SaveChangesAsync(ct);

        return Ok(new BillingDocumentProcessRowDto
        {
            Id = row.Id,
            EntryRef = row.EntryRef,
            D_Ref = row.D_Ref,
            Attachment = row.Attachment,
            AttachmentPath = row.AttachmentPath,
            Remarks = row.Remarks,
            CreatedDate = row.CreatedDate,
        });
    }

    [HttpPut("document-process/{id:int}")]
    public async Task<IActionResult> UpdateDocumentProcess(
        int id,
        [FromBody] BillingDocumentProcessSaveRequest request,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        var tenantId = _tenant.RequiredTenantId;
        var row = await _db.BillingDocumentProcesses
            .FirstOrDefaultAsync(x => x.Id == id && (x.TenantId == null || x.TenantId == tenantId), ct);
        if (row == null)
            return NotFound();

        if (!string.IsNullOrWhiteSpace(request.Remarks))
            row.Remarks = request.Remarks.Trim();

        await _db.SaveChangesAsync(ct);
        return Ok(new { success = true });
    }

    [HttpDelete("document-process/{id:int}")]
    public async Task<IActionResult> DeleteDocumentProcess(int id, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        var tenantId = _tenant.RequiredTenantId;
        var row = await _db.BillingDocumentProcesses
            .FirstOrDefaultAsync(x => x.Id == id && (x.TenantId == null || x.TenantId == tenantId), ct);
        if (row == null)
            return NotFound();

        _db.BillingDocumentProcesses.Remove(row);
        await _db.SaveChangesAsync(ct);
        return Ok(new { success = true });
    }

    [HttpGet("document-process/{id:int}/download")]
    public async Task<IActionResult> DownloadDocumentProcess(int id, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("VIEW", ct))
            return Forbid();

        var tenantId = _tenant.RequiredTenantId;
        var row = await _db.BillingDocumentProcesses.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (x.TenantId == null || x.TenantId == tenantId), ct);
        if (row == null)
            return NotFound(new { message = "Document row was not found." });

        var file = await OpenBillingDocumentProcessFileAsync(row, ct);
        if (file == null)
            return NotFound(new { message = "The attachment file was not found on the server." });

        if (inline)
        {
            Response.Headers.ContentDisposition = "inline";
            return File(file.Value.Stream, file.Value.ContentType, enableRangeProcessing: true);
        }

        return File(file.Value.Stream, file.Value.ContentType, file.Value.FileName, enableRangeProcessing: true);
    }

    private async Task<(Stream Stream, string ContentType, string FileName)?> OpenBillingDocumentProcessFileAsync(
        BillingDocumentProcess row, CancellationToken ct)
    {
        var stored = row.AttachmentPath?.Trim();
        if (string.IsNullOrWhiteSpace(stored))
            stored = row.Attachment?.Trim();
        if (string.IsNullOrWhiteSpace(stored))
            return null;

        var fromStore = await _files.OpenAccountsFileAsync(stored, ct);
        if (fromStore != null)
            return fromStore;

        var resolved = await _library.ResolveStoredFileAsync(stored, stored, null, row.CreatedDate, ct);
        if (resolved != null && System.IO.File.Exists(resolved.Value.Path))
        {
            var stream = new FileStream(resolved.Value.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return (stream, resolved.Value.ContentType, resolved.Value.FileName);
        }

        var legacy = await _library.ResolveLegacyAttachmentAsync(stored, row.CreatedDate, ct);
        if (legacy != null && System.IO.File.Exists(legacy.Value.Path))
        {
            var stream = new FileStream(legacy.Value.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return (stream, legacy.Value.ContentType, legacy.Value.FileName);
        }

        if (row.EntryId is > 0)
        {
            var entryFile = await _roznamcha.OpenLegacyEntryFileAsync(row.EntryId.Value, ct);
            if (entryFile != null)
                return entryFile;
        }

        if (!string.IsNullOrWhiteSpace(row.EntryRef))
        {
            var tenantId = _tenant.RequiredTenantId;
            var entryId = await _db.RoznamchaEntries.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Ref == row.EntryRef!.Trim())
                .Select(x => x.Id)
                .FirstOrDefaultAsync(ct);
            if (entryId > 0)
            {
                var entryFile = await _roznamcha.OpenLegacyEntryFileAsync(entryId, ct);
                if (entryFile != null)
                    return entryFile;
            }
        }

        return null;
    }

    private static string BuildNextDocumentRef(string entryRef, string? lastRef)
    {
        if (string.IsNullOrWhiteSpace(lastRef))
            return $"Doc-{entryRef}-1";

        var parts = lastRef.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 2 && int.TryParse(parts[^1], out var index))
            return $"{string.Join('-', parts[..^1])}-{index + 1}";

        return $"Doc-{entryRef}-1";
    }

    [HttpGet("{id:long}/attachments")]
    public async Task<IActionResult> GetAttachments(long id, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("VIEW", ct))
            return Forbid();

        var docs = await _db.AccountsEntryDocuments.AsNoTracking()
            .Where(x => x.TenantId == _tenant.RequiredTenantId && x.RoznamchaEntryId == id)
            .OrderByDescending(x => x.UploadedOnUtc)
            .Select(x => new
            {
                x.Id,
                x.FileName,
                x.ContentType,
                x.FileSizeBytes,
                x.Remarks,
                x.DocumentReference,
                x.UploadedOnUtc,
                x.UploadedByUserId
            })
            .ToListAsync(ct);

        return Ok(docs);
    }

    [HttpPost("{id:long}/attachments")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> UploadAttachment(long id, [FromForm] UploadAccountsFileRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("EDIT", ct))
            return Forbid();

        if (!await _db.RoznamchaEntries.AnyAsync(x => x.Id == id && x.TenantId == _tenant.RequiredTenantId, ct))
            return NotFound(new { message = "Receipt entry was not found." });

        if (request.File == null || request.File.Length == 0)
            return BadRequest(new { message = "A valid file is required." });

        var stored = await _files.SaveAccountsFileAsync(
            _tenant.RequiredTenantId,
            request.File,
            AccountsLegacyWwwrootFolder.Photos,
            ct);
        var doc = new AccountsEntryDocument
        {
            TenantId = _tenant.RequiredTenantId,
            RoznamchaEntryId = id,
            DocumentReference = await _references.DocumentReferenceAsync(_tenant.RequiredTenantId, ct),
            StoredPath = stored.StoredPath,
            FileName = stored.FileName,
            ContentType = stored.ContentType,
            FileSizeBytes = stored.FileSizeBytes,
            Remarks = request.Remarks?.Trim(),
            UploadedByUserId = UserId(),
            UploadedOnUtc = DateTime.UtcNow
        };
        _db.AccountsEntryDocuments.Add(doc);
        await _db.SaveChangesAsync(ct);

        return Ok(new { success = true, message = "Attachment uploaded successfully.", id = doc.Id });
    }
}
