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
using Microsoft.Extensions.Caching.Memory;

namespace Accounts.Controllers;

[ApiController]
[Route("api/accounts/roznamcha")]
[Authorize]
[Produces("application/json")]
public sealed class AccountsRoznamchaController : ControllerBase
{
    private const string PaymentRozRoute = "/accounts/payment-roz";
    private const string ReceiptRozRoute = "/accounts/receipt-roz";
    private const string RoznamchaUpdateRoute = "/accounts/roznamcha-update";

    private readonly ApplicationDbContext _db;
    private readonly ITenantService _tenant;
    private readonly TenantPermissionService _tenantPermissions;
    private readonly RbacService _rbac;
    private readonly IAccountsRoznamchaService _roznamcha;
    private readonly IRoznamchaService _transactions;
    private readonly ILibraryService _library;
    private readonly IAccountService _accounts;
    private readonly IMemoryCache _cache;

    private static readonly TimeSpan RozLookupsCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly string[] DefaultRozProjectNames = ["Med Svc", "E Marketing"];

    public AccountsRoznamchaController(
        ApplicationDbContext db,
        ITenantService tenant,
        TenantPermissionService tenantPermissions,
        RbacService rbac,
        IAccountsRoznamchaService roznamcha,
        IRoznamchaService transactions,
        ILibraryService library,
        IAccountService accounts,
        IMemoryCache cache)
    {
        _db = db;
        _tenant = tenant;
        _tenantPermissions = tenantPermissions;
        _rbac = rbac;
        _roznamcha = roznamcha;
        _transactions = transactions;
        _library = library;
        _accounts = accounts;
        _cache = cache;
    }

    /// <summary>Payment (ROZ) list for the selected date range. Empty DB → empty array.</summary>
    [HttpGet("payment-roz")]
    public async Task<IActionResult> ListPaymentRoz(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin)
            return Ok(Array.Empty<object>());

        if (!_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "VIEW", ct))
            return Forbid();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = dateFrom ?? new DateOnly(today.Year, today.Month, 1);
        var to = dateTo ?? today;
        if (to < from)
            return BadRequest(new { message = "dateTo must be on or after dateFrom." });

        try
        {
            var rows = await _roznamcha.ListPaymentRozAsync(_tenant.RequiredTenantId, from, to, ct);
            return Ok(rows);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A superseded filter/navigation is a cancelled request, not an empty successful list.
            return StatusCode(499);
        }
    }

    [HttpGet("payment-roz/lookups")]
    public async Task<IActionResult> PaymentRozLookups(CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(new { categories = Array.Empty<object>(), accounts = Array.Empty<object>() });
        if (!_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "VIEW", ct)) return Forbid();

        return Ok(await LoadRoznamchaLookupsAsync(ct, "Payment"));
    }

    [HttpGet("receipt-roz")]
    public async Task<IActionResult> ListReceiptRoz(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin)
            return Ok(Array.Empty<object>());

        if (!_tenant.TenantId.HasValue || !await HasActionAsync(ReceiptRozRoute, "VIEW", ct))
            return Forbid();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = dateFrom ?? new DateOnly(today.Year, today.Month, 1);
        var to = dateTo ?? today;
        if (to < from)
            return BadRequest(new { message = "dateTo must be on or after dateFrom." });

        try
        {
            var rows = await _roznamcha.ListReceiptRozAsync(_tenant.RequiredTenantId, from, to, ct);
            return Ok(rows);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return StatusCode(499);
        }
    }

    [HttpGet("receipt-roz/lookups")]
    public async Task<IActionResult> ReceiptRozLookups(CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(new { categories = Array.Empty<object>(), accounts = Array.Empty<object>() });
        if (!_tenant.TenantId.HasValue || !await HasActionAsync(ReceiptRozRoute, "VIEW", ct)) return Forbid();

        return Ok(await LoadRoznamchaLookupsAsync(ct, "Receipt"));
    }

    /// <summary>Unified ROZ grid (legacy Sp_vgetRoznamcha parity). Optional rozTypeId filters payment/receipt type.</summary>
    [HttpGet("roznamcha-update")]
    public async Task<IActionResult> ListRoznamchaUpdate(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        [FromQuery] int? departmentId,
        [FromQuery] Guid? staffId,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin)
            return Ok(Array.Empty<object>());

        if (!_tenant.TenantId.HasValue || !await HasActionAsync(RoznamchaUpdateRoute, "VIEW", ct))
            return Forbid();

        var today = BusinessClock.Today(BusinessClock.DefaultTimeZoneId);
        var from = dateFrom ?? new DateOnly(today.Year, today.Month, 1);
        var to = dateTo ?? today;
        if (to < from)
            return BadRequest(new { message = "dateTo must be on or after dateFrom." });

        try
        {
            var rows = await _roznamcha.ListRoznamchaUpdateAsync(
                _tenant.RequiredTenantId, from, to, departmentId, staffId, ct);
            return Ok(rows);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return StatusCode(499);
        }
    }

    [HttpGet("roznamcha-update/lookups")]
    public async Task<IActionResult> RoznamchaUpdateLookups(CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(RoznamchaUpdateRoute, "VIEW", ct)) return Forbid();

        var allowedStatusIds = new HashSet<int> { 1074, 1072, 1048, 1075, 1076, 19, 1077, 1078, 1079, 1080, 1059, 1085, 1086 };
        var configured = from mapping in _db.PlatformSettingProcessStatuses.AsNoTracking()
                         where mapping.Process.IsActive &&
                               (mapping.ProcessId == 14 || mapping.Process.Name == "14" || mapping.Process.Name == "Payment" ||
                                mapping.Process.Name == "Roznamcha" || mapping.Process.Name == "RoznamchaUpdate" || mapping.Process.Name == "Roznamcha Update") &&
                               mapping.Status.IsActive &&
                               allowedStatusIds.Contains(mapping.StatusId)
                         orderby mapping.Status.Name
                         select new
                         {
                             id = mapping.StatusId,
                             name = mapping.Status.Name,
                             colorCode = mapping.Color == null ? null : mapping.Color.ColorCode,
                             fontColor = mapping.Color == null ? null : mapping.Color.FontColor
                         };
        var statuses = await configured.Distinct().ToListAsync(ct);
        if (statuses.Count == 0)
        {
            statuses = await (from s in _db.PlatformSettingStatuses.AsNoTracking()
                              where s.IsActive && allowedStatusIds.Contains(s.Id)
                              orderby s.Name
                              select new
                              {
                                  id = s.Id,
                                  name = s.Name,
                                  colorCode = (string?)null,
                                  fontColor = (string?)null
                              }).ToListAsync(ct);
        }
        return Ok(new { statuses });
    }

    [HttpGet("roznamcha-update/{id:long}/history")]
    public async Task<IActionResult> RoznamchaUpdateHistory(long id, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(RoznamchaUpdateRoute, "VIEW", ct)) return Forbid();
        try
        {
            return Ok(ApiResponse<IReadOnlyList<RozEntryProcessLogDto>>.Ok(
                await _roznamcha.ListRoznamchaUpdateHistoryAsync(_tenant.RequiredTenantId, id, ct)));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpPost("roznamcha-update/{id:long}/process-log")]
    [Idempotent]
    public async Task<IActionResult> SaveRoznamchaUpdateLog(
        long id, [FromBody] ChangeRozProcessLogRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(RoznamchaUpdateRoute, "EDIT", ct)) return Forbid();
        try
        {
            await _roznamcha.ProcessRoznamchaUpdateAsync(
                _tenant.RequiredTenantId, id, request, User.FindFirstValue(ClaimTypes.NameIdentifier), ct);
            return Ok(ApiResponse<object>.Ok(new { id }, "Follow-up saved successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpPatch("roznamcha-update/{id:long}/inline")]
    [HttpPut("roznamcha-update/{id:long}/inline")]
    [Idempotent]
    public async Task<IActionResult> UpdateRoznamchaInline(
        long id, [FromBody] UpdateRoznamchaInlineRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(RoznamchaUpdateRoute, "EDIT", ct)) return Forbid();
        try
        {
            await _roznamcha.UpdateRoznamchaInlineAsync(
                _tenant.RequiredTenantId, id, request, User.FindFirstValue(ClaimTypes.NameIdentifier), ct);
            return Ok(ApiResponse<object>.Ok(new { id }, "Entry updated successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpDelete("roznamcha-update/{id:long}")]
    [Idempotent]
    public Task<IActionResult> DeleteRoznamchaUpdate(
        long id, [FromBody] DeleteRoznamchaRequest? request, CancellationToken ct) =>
        DeleteRozEntry(id, "RECEIPT", RoznamchaUpdateRoute, request, ct);

    [HttpGet("roznamcha-update/{id:long}/attachments")]
    public async Task<IActionResult> RoznamchaUpdateAttachments(long id, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(RoznamchaUpdateRoute, "VIEW", ct)) return Forbid();
        try
        {
            return Ok(ApiResponse<IReadOnlyList<EntryAttachmentDto>>.Ok(
                await _transactions.ListAttachmentsAsync(id, ct)));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpGet("roznamcha-update/attachments/{attachmentId:long}/download")]
    public async Task<IActionResult> DownloadRoznamchaUpdateAttachment(long attachmentId, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(RoznamchaUpdateRoute, "VIEW", ct)) return Forbid();
        var entryExists = await _db.AccountsEntryDocuments.AsNoTracking().AnyAsync(
            x => x.Id == attachmentId && x.RoznamchaEntryId != null, ct);
        if (!entryExists) return NotFound(ApiResponse<object?>.Fail("Attachment was not found."));
        var opened = await _transactions.OpenAttachmentAsync(attachmentId, ct);
        return opened is null
            ? NotFound(ApiResponse<object?>.Fail("Attachment file was not found."))
            : File(opened.Value.Stream, opened.Value.ContentType, opened.Value.FileName);
    }

    [HttpGet("show-record")]
    public async Task<IActionResult> ListHiddenRecords(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(Array.Empty<AccountsRecordRowDto>());
        if (!_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "VIEW", ct)) return Forbid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var startDate = dateFrom ?? new DateOnly(today.Year, today.Month, 1);
        var endDate = dateTo ?? today;
        if (endDate < startDate) return BadRequest(new { message = "dateTo must be on or after dateFrom." });

        var rows = await (
            from entry in _db.RoznamchaEntries.AsNoTracking()
            join type in _db.AccountsRoznamchaTypes.AsNoTracking() on entry.RoznamchaTypeId equals type.Id into typeRows
            from type in typeRows.DefaultIfEmpty()
            join category in _db.AccountsCategories.AsNoTracking() on entry.CategoryId equals category.Id into categoryRows
            from category in categoryRows.DefaultIfEmpty()
            join fromAccount in _db.AccountsChartAccounts.AsNoTracking() on entry.FromAccountId equals fromAccount.Id into fromRows
            from fromAccount in fromRows.DefaultIfEmpty()
            join toAccount in _db.AccountsChartAccounts.AsNoTracking() on entry.ToAccountId equals toAccount.Id into toRows
            from toAccount in toRows.DefaultIfEmpty()
            join status in _db.PlatformSettingStatuses.AsNoTracking() on entry.EnterStatusId equals status.Id into statusRows
            from status in statusRows.DefaultIfEmpty()
            where (entry.IsDeleted || !entry.IsShow) && entry.TransDate >= startDate && entry.TransDate <= endDate
            orderby entry.TransDate descending, entry.Id descending
            select new AccountsRecordRowDto
            {
                Id = entry.Id, SerialNo = entry.SNo, ReferenceNo = entry.Ref,
                Type = type == null ? null : type.Name, TransactionDate = entry.TransDate,
                CreatedOnUtc = entry.CreatedOnUtc, Category = category == null ? null : category.Name,
                FromAccount = fromAccount == null ? null : fromAccount.AccountName,
                ToAccount = toAccount == null ? null : toAccount.AccountName,
                Amount = (entry.Amount ?? 0) + (entry.Adjustment ?? 0), UsdAmount = entry.UsdAmount ?? 0,
                Status = status == null ? null : status.Name, Description = entry.Descriptions,
                Remarks = entry.Remarks, IsHidden = !entry.IsShow, IsDeleted = entry.IsDeleted,
                IsManual = entry.IsManual, IsSettled = entry.IsSettled
            }).ToListAsync(ct);
        var manualSettleScope = await RozManualSettleStatus.LoadScopeAsync(_db, _tenant.RequiredTenantId, ct);
        foreach (var row in rows)
        {
            var unaccounted = RozManualSettleStatus.IsUnaccountedAccountName(row.FromAccount)
                || RozManualSettleStatus.IsUnaccountedAccountName(row.ToAccount);
            var allowed = manualSettleScope.Enabled && unaccounted;
            if (allowed && (RozManualSettleStatus.IsManualSettleName(row.Status)
                || RozManualSettleStatus.ShouldUseManualSettle(row.IsManual, row.IsSettled, null) &&
                   (string.Equals(row.Status, "Settled", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Status, "Manual", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Status, "Settled (IMS)", StringComparison.OrdinalIgnoreCase))))
                row.Status = RozManualSettleStatus.Name;
            else if (RozManualSettleStatus.IsManualSettleName(row.Status))
                row.Status = "Settled";
        }
        return Ok(rows);
    }

    [HttpPost("show-record/{id:long}/restore")]
    [Idempotent]
    public async Task<IActionResult> RestoreRecord(long id, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "EDIT", ct))
            return Forbid();
        var row = await _db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row == null) return NotFound(ApiResponse<object?>.Fail("Record was not found."));
        row.IsDeleted = false;
        row.IsShow = true;
        row.UpdatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        row.UpdatedOnUtc = DateTime.UtcNow;
        _db.RoznamchaEntryProcessLogs.Add(new Accounts.Models.RoznamchaEntryProcessLog
        {
            TenantId = _tenant.RequiredTenantId, RoznamchaEntryId = row.Id,
            Action = "Restored", ProcessedByUserId = row.UpdatedByUserId
        });
        await _db.SaveChangesAsync(ct);
        return Ok(ApiResponse<object>.Ok(new { id }, "Record restored successfully."));
    }

    [HttpGet("hidden-records/categories")]
    [HttpGet("show-record/categories")]
    public async Task<IActionResult> ListHiddenCategories(CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(Array.Empty<HiddenCategoryRowDto>());
        if (!_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "VIEW", ct)) return Forbid();
        var rows = await _accounts.ListHiddenCategoriesAsync(ct);
        return Ok(rows);
    }

    [HttpGet("hidden-records/accounts")]
    [HttpGet("show-record/accounts")]
    public async Task<IActionResult> ListHiddenAccounts(
        [FromQuery] int? categoryId, [FromQuery] int? parentAccountId, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(Array.Empty<HiddenAccountRowDto>());
        if (!_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "VIEW", ct)) return Forbid();
        var rows = await _accounts.ListHiddenAccountsAsync(categoryId, parentAccountId, ct);
        return Ok(rows);
    }

    [HttpGet("hidden-records/sub-accounts/{accountId:int}")]
    [HttpGet("show-record/sub-accounts/{accountId:int}")]
    public async Task<IActionResult> ListHiddenSubAccounts(int accountId, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(Array.Empty<HiddenAccountRowDto>());
        if (!_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "VIEW", ct)) return Forbid();
        var rows = await _accounts.ListHiddenAccountsAsync(null, accountId, ct);
        return Ok(rows);
    }

    [HttpGet("hidden-records/ledger")]
    [HttpGet("show-record/ledger")]
    public async Task<IActionResult> GetHiddenAccountLedger(
        [FromQuery] int? accountId, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(Array.Empty<AccountLedgerDto>());
        if (!_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "VIEW", ct)) return Forbid();
        if (!accountId.HasValue || accountId.Value <= 0)
            return BadRequest(ApiResponse<object?>.Fail("accountId query parameter is required."));
        var rows = await _accounts.GetHiddenAccountLedgerAsync(accountId.Value, dateFrom, dateTo, ct);
        return Ok(rows);
    }

    [HttpGet("hidden-records/ledger/{accountId:int}")]
    [HttpGet("show-record/ledger/{accountId:int}")]
    public async Task<IActionResult> GetHiddenAccountLedgerByRoute(
        int accountId, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin) return Ok(Array.Empty<AccountLedgerDto>());
        if (!_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "VIEW", ct)) return Forbid();
        var rows = await _accounts.GetHiddenAccountLedgerAsync(accountId, dateFrom, dateTo, ct);
        return Ok(rows);
    }

    [HttpPost("hidden-records/transfer")]
    [HttpPost("show-record/transfer")]
    [Idempotent]
    public async Task<IActionResult> TransferHiddenEntry(
        [FromBody] HiddenLedgerTransferRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync("/accounts/show-record", "EDIT", ct))
            return Forbid();
        try
        {
            await _accounts.TransferHiddenEntryAsync(request, ct);
            return Ok(ApiResponse<object>.Ok(new { request.EntryId, request.TransferAccountId, request.TransferSide }, "Transfer completed successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    private async Task EnsureDefaultRozProjectsAsync(CancellationToken ct)
    {
        var tenantId = _tenant.TenantId;
        if (tenantId is null or <= 0) return;

        var existing = await _db.AccountsProjects.ToListAsync(ct);
        var changed = false;
        foreach (var name in DefaultRozProjectNames)
        {
            var row = existing.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (row == null)
            {
                _db.AccountsProjects.Add(new AccountsProject
                {
                    TenantId = tenantId.Value,
                    Name = name,
                    IsActive = true
                });
                changed = true;
                continue;
            }

            if (!row.IsActive)
            {
                row.IsActive = true;
                changed = true;
            }
        }

        if (!changed) return;

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            foreach (var entry in _db.ChangeTracker.Entries<AccountsProject>().Where(x => x.State != EntityState.Unchanged))
                entry.State = EntityState.Detached;
        }

        _cache.Remove($"roz-lookups:v1:{tenantId}:Payment");
        _cache.Remove($"roz-lookups:v1:{tenantId}:Receipt");
        _cache.Remove($"roz-lookups:v2:{tenantId}:Payment");
        _cache.Remove($"roz-lookups:v2:{tenantId}:Receipt");
    }

    private async Task<object> LoadRoznamchaLookupsAsync(CancellationToken ct, string processName)
    {
        await EnsureDefaultRozProjectsAsync(ct);

        var tenantId = _tenant.TenantId ?? 0;
        var cacheKey = $"roz-lookups:v2:{tenantId}:{processName}";
        if (_cache.TryGetValue(cacheKey, out object? cached) && cached != null)
            return cached;

        var categories = await _db.AccountsCategories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.Code }).ToListAsync(ct);
        var accounts = await _db.RoznamchaToAccountCategories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.ToAccountName)
            .Select(x => new
            {
                Id = x.ToAccountId,
                CategoryId = x.ToCategoryId,
                x.ParentId,
                AccountName = x.ToAccountName,
                AccountNumber = x.ToAccountNumber,
                AccountCode = x.ToAccountCode
            }).ToListAsync(ct);
        var transactionTypes = await _db.AccountsTransTypes.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct);
        var projects = await _db.AccountsProjects.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name }).ToListAsync(ct);
        var currencies = await _db.AccountsCurrencies.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct);
        var transactionModes = await _db.AccountsTransModes.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct);
        var taxTypes = await _db.AccountsTaxTypes.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Code, x.Name, x.DefaultRate }).ToListAsync(ct);
        var statuses = await RoznamchaStatusCatalog.Query(_db, processName).OrderBy(x => x.Name).ToListAsync(ct);
        var libraryDocuments = await _db.LibraryDocuments.AsNoTracking()
            .Where(x => x.IsActive && x.AssetKind == "Document")
            .OrderByDescending(x => x.CreatedOnUtc).Take(100)
            .Select(x => new
            {
                x.Id,
                DocumentReference = x.DocumentReference ?? ("Doc-" + x.Id),
                x.Title,
                x.LibraryTypeId,
                LibraryTypeName = x.LibraryType == null ? null : x.LibraryType.Name,
                x.LibrarySubTypeId
            }).ToListAsync(ct);
        var products = await _db.SaleRoznamchaProducts.AsNoTracking()
            .Where(x => x.IsActive && !x.IsDeleted)
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                x.Id,
                ProductCode = x.ProductCode,
                Name = x.Name,
                QuantityOnHand = x.QuantityOnHand,
                PurchasePrice = x.PurchasePrice,
                x.CurrencyId
            }).ToListAsync(ct);

        var payload = new { categories, accounts, transactionTypes, projects, currencies, transactionModes, taxTypes, statuses, libraryDocuments, products };
        if (projects.Count > 0)
        {
            _cache.Set(cacheKey, payload, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = RozLookupsCacheTtl,
                Size = 1
            });
        }
        return payload;
    }

    [HttpGet("payment-roz/inventory-lots")]
    public async Task<IActionResult> ListPaymentRozInventoryLots(
        [FromQuery] long? productId,
        [FromQuery] int? toAccountId,
        [FromQuery] int? fromAccountId,
        [FromQuery] bool availableOnly = false,
        CancellationToken ct = default)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "VIEW", ct))
            return Forbid();
        var rows = await _transactions.ListPaymentInventoryLotsAsync(productId, toAccountId, fromAccountId, availableOnly, ct);
        return Ok(ApiResponse<IReadOnlyList<PaymentRozInventoryLotDto>>.Ok(rows));
    }

    [HttpGet("payment-roz/workflow-permissions")]
    public Task<IActionResult> GetPaymentRozWorkflowPermissions(CancellationToken ct) =>
        GetRozWorkflowPermissions(PaymentRozRoute, "Payment", ct);

    [HttpGet("receipt-roz/workflow-permissions")]
    public Task<IActionResult> GetReceiptRozWorkflowPermissions(CancellationToken ct) =>
        GetRozWorkflowPermissions(ReceiptRozRoute, "Receipt", ct);

    private IQueryable<Accounts.Models.ProcessActionAuthority> MyRozAuthorities(string processName) =>
        RozWorkflowAccess.Assigned(_db, _tenant.RequiredTenantId, User.FindFirstValue(ClaimTypes.NameIdentifier), processName);

    private async Task<IActionResult> GetRozWorkflowPermissions(string route, string processName, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct))
            return Forbid();

        var actions = await MyRozAuthorities(processName).Select(a => a.ActionCode).ToListAsync(ct);
        var processCode = ProcessWorkflowPinRules.RozProcessCode(processName);
        var tenantId = _tenant.RequiredTenantId;
        return Ok(ApiResponse<object>.Ok(new
        {
            canProcess = actions.Contains("PROCESS"),
            canApprove = actions.Contains("APPROVE"),
            canSettle = actions.Contains("SETTLE"),
            canUnsettle = actions.Contains("UNSETTLE") && await HasActionAsync(route, "EDIT", ct),
            canDelete = actions.Contains("DELETE") && await HasActionAsync(route, "DELETE", ct),
            pinProcess = await ProcessWorkflowPinRules.IsRequiredAsync(_db, tenantId, processCode, "PROCESS", ct),
            pinApprove = await ProcessWorkflowPinRules.IsRequiredAsync(_db, tenantId, processCode, "APPROVE", ct),
            pinSettle = await ProcessWorkflowPinRules.IsRequiredAsync(_db, tenantId, processCode, "SETTLE", ct),
            pinUnsettle = await ProcessWorkflowPinRules.IsRequiredAsync(
                _db, tenantId, RozWorkflowAccess.ReverseModule(processName), "UNSETTLE", ct),
            pinDelete = await ProcessWorkflowPinRules.IsRequiredAsync(_db, tenantId, processCode, "DELETE", ct)
        }));
    }

    [HttpGet("receipt-roz/inventory-lots")]
    public async Task<IActionResult> ListReceiptRozInventoryLots(
        [FromQuery] long? productId,
        [FromQuery] int? fromAccountId,
        [FromQuery] bool availableOnly = true,
        CancellationToken ct = default)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(ReceiptRozRoute, "VIEW", ct))
            return Forbid();
        var rows = await _transactions.ListPaymentInventoryLotsAsync(productId, null, fromAccountId, availableOnly, ct);
        return Ok(ApiResponse<IReadOnlyList<PaymentRozInventoryLotDto>>.Ok(rows));
    }

    [HttpGet("payment-roz/{id:long}/inventory-completion")]
    public async Task<IActionResult> GetPaymentRozInventoryCompletion(long id, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "VIEW", ct))
            return Forbid();
        try
        {
            var row = await _transactions.GetPaymentRozInventoryCompletionAsync(id, ct);
            return Ok(ApiResponse<PaymentRozInventoryCompletionDto>.Ok(row));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpPost("payment-roz/{id:long}/inventory-platform-splits")]
    [Idempotent]
    public async Task<IActionResult> PostPaymentRozPlatformSplits(
        long id,
        [FromBody] PostPaymentRozPlatformSplitsRequest request,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "EDIT", ct))
            return Forbid();
        try
        {
            var row = await _transactions.PostPaymentRozPlatformSplitsAsync(id, request, ct);
            return Ok(ApiResponse<PaymentRozInventoryCompletionDto>.Ok(row, "Inventory posted for selected platforms."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpGet("payment-roz/next-lot-number")]
    public async Task<IActionResult> PreviewPaymentRozLotNumber(
        [FromQuery] long? productId,
        [FromQuery] int? toAccountId,
        [FromQuery] int? departmentAccountId,
        [FromQuery] DateOnly? purchasedDate,
        CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "VIEW", ct))
            return Forbid();
        try
        {
            var lotNumber = await _transactions.PreviewNextInventoryLotNumberAsync(
                productId,
                toAccountId,
                departmentAccountId,
                purchasedDate,
                ct);
            return Ok(ApiResponse<string>.Ok(lotNumber));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(ex.Message));
        }
    }

    [HttpPost("payment-roz")]
    [Idempotent]
    public async Task<IActionResult> CreatePaymentRoz([FromBody] CreateRoznamchaPaymentRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "ADD", ct))
            return Forbid();
        try
        {
            request.TransactionTypeId ??= await _db.AccountsTransTypes.AsNoTracking()
                .Where(x => x.IsActive && x.Code == "PAYMENT")
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(ct);
            request.IsSettled = false;
            request.EntryStatusId = await RoznamchaStatusCatalog.Query(_db, "Payment")
                .Where(x => x.Code == "ENTERED")
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(ct);
            var row = await _transactions.CreateAsync(1, request, ct);
            return Ok(ApiResponse<RoznamchaEntryDto>.Ok(row, "Payment added successfully."));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(ex.Message));
        }
    }

    [HttpGet("payment-roz/{id:long}")]
    public Task<IActionResult> GetPaymentRoz(long id, CancellationToken ct) => GetRozEntry(id, "PAYMENT", PaymentRozRoute, ct);

    [HttpPut("payment-roz/{id:long}")]
    [Idempotent]
    public Task<IActionResult> UpdatePaymentRoz(long id, [FromBody] CreateRoznamchaPaymentRequest request, CancellationToken ct) =>
        UpdateRozEntry(id, 1, request, PaymentRozRoute, ct);

    [HttpDelete("payment-roz/{id:long}")]
    [Idempotent]
    public Task<IActionResult> DeletePaymentRoz(long id, [FromBody] DeleteRoznamchaRequest? request, CancellationToken ct) =>
        DeleteRozEntry(id, "PAYMENT", PaymentRozRoute, request, ct);

    [HttpPost("payment-roz/{id:long}/restore")]
    [Idempotent]
    public Task<IActionResult> RestorePaymentRoz(long id, CancellationToken ct) =>
        RestoreRozEntry(id, "PAYMENT", PaymentRozRoute, ct);

    [HttpPatch("payment-roz/{id:long}/inline")]
    [HttpPut("payment-roz/{id:long}/inline")]
    public Task<IActionResult> UpdatePaymentRozInline(long id, [FromBody] UpdateRozGridInlineRequest request, CancellationToken ct) =>
        UpdateRozGridInline(id, PaymentRozRoute, request, ct);

    [HttpPost("payment-roz/{id:long}/attachments")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> AddPaymentAttachment(long id, [FromForm] UploadAccountsFileRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(PaymentRozRoute, "ADD", ct))
            return Forbid();
        try
        {
            var row = await _transactions.AddAttachmentAsync(id, request.File, request.Remarks, ct);
            return Ok(ApiResponse<EntryAttachmentDto>.Ok(row, "Attachment uploaded successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpPost("payment-roz/process-selected")]
    [Idempotent]
    public async Task<IActionResult> ProcessSelectedPayments([FromBody] ProcessReceiptRozRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(PaymentRozRoute, "VIEW", ct))
            return Forbid();

        var paymentTypeId = await ResolveRoznamchaTypeIdAsync("PAYMENT", ct);
        if (!paymentTypeId.HasValue)
            return BadRequest(ApiResponse<object?>.Fail("Payment type configuration is missing."));

        return await ProcessSelectedRozEntriesAsync(
            request, paymentTypeId.Value, "Payment", "payment", ct);
    }

    [HttpPost("payment-roz/settle")]
    [Idempotent]
    public async Task<IActionResult> SettlePayments([FromBody] SettleReceiptRozRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(PaymentRozRoute, "VIEW", ct))
            return Forbid();

        var paymentTypeId = await ResolveRoznamchaTypeIdAsync("PAYMENT", ct);
        if (!paymentTypeId.HasValue)
            return BadRequest(ApiResponse<object?>.Fail("Payment type configuration is missing."));

        return await SettleRozEntriesAsync(request, paymentTypeId.Value, "Payment", "payment", ct);
    }

    [HttpPost("payment-roz/unsettle")]
    [Idempotent]
    public async Task<IActionResult> UnsettlePayments([FromBody] UnsettlePaymentRozRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(PaymentRozRoute, "VIEW", ct) || !await HasActionAsync(PaymentRozRoute, "EDIT", ct))
            return Forbid();

        var authorityError = await GuardRozReverseAuthorityAsync("Payment", request.PinCode, ct);
        if (authorityError != null) return authorityError;
        if (string.IsNullOrWhiteSpace(request.Reason))
            return BadRequest(ApiResponse<object?>.Fail("A reversal reason is required."));

        var paymentTypeId = await ResolveRoznamchaTypeIdAsync("PAYMENT", ct);
        if (!paymentTypeId.HasValue)
            return BadRequest(ApiResponse<object?>.Fail("Payment type configuration is missing."));

        try
        {
            var count = await _transactions.ReversePaymentSettlementAsync(paymentTypeId.Value, request.Ids, request.Reason.Trim(), ct);
            return Ok(ApiResponse<object>.Ok(new { unsettledCount = count },
                $"{count} payment(s) reversed to Approved and removed from bank settlement."));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(ex.Message));
        }
        catch (DbUpdateException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(UnsettleSaveError(ex)));
        }
    }

    [HttpPost("receipt-roz")]
    [Idempotent]
    public async Task<IActionResult> CreateReceiptRoz([FromBody] CreateRoznamchaReceiptRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(ReceiptRozRoute, "ADD", ct))
            return Forbid();
        try
        {
            request.TransactionTypeId ??= await _db.AccountsTransTypes.AsNoTracking()
                .Where(x => x.IsActive && x.Code == "RECEIPT")
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(ct);
            request.IsSettled = false;
            request.EntryStatusId = await RoznamchaStatusCatalog.Query(_db, "Receipt")
                .Where(x => x.Code == "ENTERED")
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(ct);
            var row = await _transactions.CreateAsync(2, request, ct);
            return Ok(ApiResponse<RoznamchaEntryDto>.Ok(row, "Receipt added successfully."));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(ex.Message));
        }
    }

    [HttpGet("receipt-roz/{id:long}")]
    public Task<IActionResult> GetReceiptRoz(long id, CancellationToken ct) => GetRozEntry(id, "RECEIPT", ReceiptRozRoute, ct);

    [HttpPut("receipt-roz/{id:long}")]
    [Idempotent]
    public Task<IActionResult> UpdateReceiptRoz(long id, [FromBody] CreateRoznamchaReceiptRequest request, CancellationToken ct) =>
        UpdateRozEntry(id, 2, request, ReceiptRozRoute, ct);

    [HttpDelete("receipt-roz/{id:long}")]
    [Idempotent]
    public Task<IActionResult> DeleteReceiptRoz(long id, [FromBody] DeleteRoznamchaRequest? request, CancellationToken ct) =>
        DeleteRozEntry(id, "RECEIPT", ReceiptRozRoute, request, ct);

    [HttpPost("receipt-roz/{id:long}/restore")]
    [Idempotent]
    public Task<IActionResult> RestoreReceiptRoz(long id, CancellationToken ct) =>
        RestoreRozEntry(id, "RECEIPT", ReceiptRozRoute, ct);

    [HttpPatch("receipt-roz/{id:long}/inline")]
    [HttpPut("receipt-roz/{id:long}/inline")]
    public Task<IActionResult> UpdateReceiptRozInline(long id, [FromBody] UpdateRozGridInlineRequest request, CancellationToken ct) =>
        UpdateRozGridInline(id, ReceiptRozRoute, request, ct);

    [HttpGet("entry/{id:long}/attachments")]
    public async Task<IActionResult> ListEntryAttachments(long id, CancellationToken ct)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        try { return Ok(ApiResponse<IReadOnlyList<EntryAttachmentDto>>.Ok(await _transactions.ListAttachmentsAsync(id, ct))); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpPost("entry/{id:long}/attachments")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> AddEntryAttachment(long id, [FromForm] UploadAccountsFileRequest request, CancellationToken ct)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || (!await HasActionAsync(route, "ADD", ct) && !await HasActionAsync(route, "EDIT", ct)))
            return Forbid();
        try
        {
            var row = await _transactions.AddAttachmentAsync(id, request.File, request.Remarks, ct);
            return Ok(ApiResponse<EntryAttachmentDto>.Ok(row, "Attachment uploaded successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpGet("entry/{id:long}/process-log")]
    public async Task<IActionResult> ListEntryProcessLog(long id, CancellationToken ct)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        try { return Ok(ApiResponse<IReadOnlyList<RoznamchaProcessLogDto>>.Ok(await _transactions.ListProcessLogsAsync(id, ct))); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpGet("entry/{id:long}/library-documents")]
    public async Task<IActionResult> ListLibraryDocuments(long id, CancellationToken ct)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        try { return Ok(ApiResponse<IReadOnlyList<LibraryDocumentLinkDto>>.Ok(await _transactions.ListLibraryDocumentsAsync(id, ct))); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpGet("library-documents/picker")]
    public async Task<IActionResult> SearchLibraryDocumentsForEntry(
        [FromQuery] string kind, [FromQuery] string? search, [FromQuery] int? typeId,
        [FromQuery] int? subTypeId, [FromQuery] int take = 30, CancellationToken ct = default)
    {
        var route = kind.Equals("receipt", StringComparison.OrdinalIgnoreCase)
            ? ReceiptRozRoute
            : kind.Equals("payment", StringComparison.OrdinalIgnoreCase)
                ? PaymentRozRoute
                : null;
        if (route == null) return BadRequest(ApiResponse<object?>.Fail("kind must be payment or receipt."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        return Ok(ApiResponse<IReadOnlyList<LibraryPickerItemDto>>.Ok(
            await _library.SearchDocumentsAsync(search, typeId, subTypeId, take, ct)));
    }

    [HttpGet("entry/{id:long}/library-documents/picker")]
    public async Task<IActionResult> SearchLibraryDocuments(
        long id, [FromQuery] string? search, [FromQuery] int? typeId,
        [FromQuery] int? subTypeId, [FromQuery] int take = 30, CancellationToken ct = default)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        return Ok(ApiResponse<IReadOnlyList<LibraryPickerItemDto>>.Ok(
            await _library.SearchDocumentsAsync(search, typeId, subTypeId, take, ct)));
    }

    [HttpPost("entry/{id:long}/library-documents")]
    public async Task<IActionResult> LinkLibraryDocuments(long id, [FromBody] LinkLibraryDocumentsRequest request, CancellationToken ct)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "EDIT", ct)) return Forbid();
        try
        {
            var rows = await _transactions.LinkLibraryDocumentsAsync(id, request.LibraryDocumentIds, ct);
            return Ok(ApiResponse<IReadOnlyList<LibraryDocumentLinkDto>>.Ok(rows, "Library document(s) linked successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpDelete("entry/{id:long}/library-documents/{documentId:long}")]
    public async Task<IActionResult> UnlinkLibraryDocument(long id, long documentId, CancellationToken ct)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "EDIT", ct)) return Forbid();
        try
        {
            await _transactions.UnlinkLibraryDocumentAsync(id, documentId, ct);
            return Ok(ApiResponse<object?>.Ok(null, "Library document unlinked successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpGet("entry/{id:long}/library-documents/{documentId:long}/download")]
    public async Task<IActionResult> DownloadLibraryDocument(long id, long documentId, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        var linked = await _db.RoznamchaLibraryDocuments.AsNoTracking()
            .AnyAsync(x => x.RoznamchaEntryId == id && x.LibraryDocumentId == documentId, ct);
        if (!linked) return NotFound(ApiResponse<object?>.Fail("Linked library document was not found."));
        var file = await _library.GetDocumentFileAsync(documentId, activeOnly: true, ct: ct);
        if (file == null || !System.IO.File.Exists(file.Value.Path))
            return NotFound(ApiResponse<object?>.Fail("Library document file was not found."));
        return inline
            ? PhysicalFile(file.Value.Path, file.Value.ContentType, enableRangeProcessing: true)
            : PhysicalFile(file.Value.Path, file.Value.ContentType, file.Value.FileName, enableRangeProcessing: true);
    }

    [HttpGet("entry/{id:long}/stored-file")]
    public async Task<IActionResult> OpenEntryStoredFile(long id, CancellationToken ct = default)
    {
        var route = await ResolveEntryRouteAsync(id, ct);
        if (route is null) return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        var file = await _transactions.OpenLegacyEntryFileAsync(id, ct);
        if (file is null)
            return NotFound(ApiResponse<object?>.Fail("The attachment file was not found on the server."));
        Response.Headers.ContentDisposition = "inline";
        return File(file.Value.Stream, file.Value.ContentType, enableRangeProcessing: true);
    }

    [HttpGet("attachments/{attachmentId:long}/download")]
    public async Task<IActionResult> DownloadEntryAttachment(long attachmentId, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        var entryId = await _transactions.ResolveRoznamchaEntryIdForAttachmentAsync(attachmentId, ct);
        if (!entryId.HasValue) return NotFound(ApiResponse<object?>.Fail("Attachment was not found."));
        var route = await ResolveEntryRouteAsync(entryId.Value, ct);
        if (route is null || _tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct)) return Forbid();
        var file = await _transactions.OpenAttachmentAsync(attachmentId, ct);
        if (file is null) return NotFound(ApiResponse<object?>.Fail("Attachment file was not found."));
        return inline
            ? File(file.Value.Stream, file.Value.ContentType)
            : File(file.Value.Stream, file.Value.ContentType, file.Value.FileName);
    }

    [HttpDelete("attachments/{attachmentId:long}")]
    public async Task<IActionResult> DeleteEntryAttachment(long attachmentId, CancellationToken ct)
    {
        var entryId = await _db.AccountsEntryDocuments.AsNoTracking()
            .Where(x => x.Id == attachmentId && x.RoznamchaEntryId != null)
            .Select(x => x.RoznamchaEntryId).FirstOrDefaultAsync(ct);
        if (!entryId.HasValue) return NotFound(ApiResponse<object?>.Fail("Attachment was not found."));
        var route = await ResolveEntryRouteAsync(entryId.Value, ct);
        if (route is null || _tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "EDIT", ct)) return Forbid();
        await _transactions.DeleteAttachmentAsync(attachmentId, ct);
        return Ok(ApiResponse<object?>.Ok(null, "Attachment deleted successfully."));
    }

    [HttpPost("roznamcha-update/status-selected")]
    [Idempotent]
    public async Task<IActionResult> UpdateSelectedStatus([FromBody] BulkRoznamchaStatusRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(RoznamchaUpdateRoute, "EDIT", ct)) return Forbid();
        var ids = request.Ids.Where(x => x > 0).Distinct().ToArray();
        if (ids.Length == 0) return BadRequest(ApiResponse<object?>.Fail("Select at least one entry."));
        var status = await RoznamchaStatusCatalog.Query(_db).FirstOrDefaultAsync(x => x.Id == request.EntryStatusId, ct);
        if (status is null) return BadRequest(ApiResponse<object?>.Fail("Selected status was not found."));
        var entries = await _db.RoznamchaEntries.Where(x => x.TenantId == _tenant.RequiredTenantId && ids.Contains(x.Id) && !x.IsDeleted).ToListAsync(ct);
        if (entries.Count != ids.Length) return BadRequest(ApiResponse<object?>.Fail("One or more entries were not found."));
        var action = RozWorkflowAccess.StatusAction(status.Code);
        foreach (var type in entries.Select(x => x.RoznamchaTypeId).Distinct())
        {
            var module = await RoznamchaStatusCatalog.ProcessForEntryAsync(_db, type, ct);
            if (module == null) continue;
            var route = module == "Payment" ? PaymentRozRoute : ReceiptRozRoute;
            if (action == null || !await HasActionAsync(route, "VIEW", ct) ||
                !await MyRozAuthorities(module).AnyAsync(a => a.ActionCode == action, ct))
                return Forbid();
            var pinError = await GuardRozPinAsync(ProcessWorkflowPinRules.RozProcessCode(module), action, request.PinCode, ct);
            if (pinError != null) return pinError;
        }
        var settledStatusIds = await RoznamchaStatusCatalog.Query(_db)
            .Where(status => status.Code == "SETTLED" || status.Name == "Settled")
            .Select(status => status.Id)
            .ToListAsync(ct);
        var terminalEntryId = await _db.RoznamchaEntryProcessLogs.AsNoTracking()
            .Where(log => log.RoznamchaEntryId.HasValue && ids.Contains(log.RoznamchaEntryId.Value) &&
                ((log.StatusId.HasValue && settledStatusIds.Contains(log.StatusId.Value)) || log.Action.StartsWith("Settled")) &&
                !_db.RoznamchaEntryProcessLogs.Any(reverse =>
                    reverse.RoznamchaEntryId == log.RoznamchaEntryId &&
                    (reverse.Action == "SettlementReversed" || reverse.Action == "Unsettled") &&
                    reverse.ProcessedOnUtc > log.ProcessedOnUtc))
            .Select(log => (long?)log.RoznamchaEntryId)
            .FirstOrDefaultAsync(ct);
        var terminalEntry = entries.FirstOrDefault(entry =>
            entry.IsSettled || !string.IsNullOrWhiteSpace(entry.BankLtRef) || entry.Id == terminalEntryId);
        if (terminalEntry != null)
            return BadRequest(ApiResponse<object?>.Fail(
                $"{terminalEntry.Ref ?? terminalEntry.Id.ToString()} is settled and final. " +
                "Use the authorized Unsettle workflow before any status change."));
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var approved = status.Code.Equals("APPROVED", StringComparison.OrdinalIgnoreCase) ||
                       status.Code.Equals("APPROVE", StringComparison.OrdinalIgnoreCase);
        var autoSettledCount = 0;
        var updatedCount = 0;
        foreach (var entry in entries)
        {
            var processName = await RoznamchaStatusCatalog.ProcessForEntryAsync(_db, entry.RoznamchaTypeId, ct);
            if (!await RoznamchaStatusCatalog.Query(_db, processName).AnyAsync(x => x.Id == request.EntryStatusId, ct))
                return BadRequest(ApiResponse<object?>.Fail("Selected status is not configured for this entry's process."));
            if (entry.IsLocked && entry.EnterStatusId != request.EntryStatusId)
                return BadRequest(ApiResponse<object?>.Fail($"Locked entry {entry.Ref ?? entry.Id.ToString()} cannot be changed."));
            if (approved && processName != null && entry.IsApproved && entry.EnterStatusId == request.EntryStatusId)
                continue;
            entry.EnterStatusId = request.EntryStatusId;
            if (approved)
            {
                entry.IsApproved = true;
                entry.IsLocked = processName != null;
            }
            entry.UpdatedByUserId = userId;
            entry.UpdatedOnUtc = DateTime.UtcNow;
            _db.RoznamchaEntryProcessLogs.Add(new Accounts.Models.RoznamchaEntryProcessLog
            {
                TenantId = _tenant.RequiredTenantId, RoznamchaEntryId = entry.Id,
                Action = $"Status:{status.Code}", Notes = request.Comments,
                StatusId = request.EntryStatusId,
                ProcessedByUserId = userId
            });
            if (approved && await RozApprovalSettlement.TryMatchAsync(_db, entry, processName, userId, ct))
                autoSettledCount++;
            updatedCount++;
        }
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(ApiResponse<object?>.Fail("A bank line or entry changed. Refresh and try again.")); }
        return Ok(ApiResponse<object>.Ok(new { updatedCount, autoSettledCount }, $"{updatedCount} entry(s) updated successfully."));
    }

    [HttpPost("receipt-roz/{id:long}/attachments")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> AddReceiptAttachment(long id, [FromForm] UploadAccountsFileRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(ReceiptRozRoute, "ADD", ct))
            return Forbid();
        try
        {
            var row = await _transactions.AddAttachmentAsync(id, request.File, request.Remarks, ct);
            return Ok(ApiResponse<EntryAttachmentDto>.Ok(row, "Attachment uploaded successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    [HttpPost("receipt-roz/process-selected")]
    [Idempotent]
    public async Task<IActionResult> ProcessSelectedReceipts([FromBody] ProcessReceiptRozRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(ReceiptRozRoute, "VIEW", ct))
            return Forbid();

        var receiptTypeId = await ResolveRoznamchaTypeIdAsync("RECEIPT", ct);
        if (!receiptTypeId.HasValue)
            return BadRequest(ApiResponse<object?>.Fail("Receipt type configuration is missing."));

        return await ProcessSelectedRozEntriesAsync(
            request, receiptTypeId.Value, "Receipt", "receipt", ct);
    }

    [HttpPost("receipt-roz/settle")]
    [Idempotent]
    public async Task<IActionResult> SettleReceipts([FromBody] SettleReceiptRozRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(ReceiptRozRoute, "VIEW", ct))
            return Forbid();

        var receiptTypeId = await ResolveRoznamchaTypeIdAsync("RECEIPT", ct);
        if (!receiptTypeId.HasValue)
            return BadRequest(ApiResponse<object?>.Fail("Receipt type configuration is missing."));

        return await SettleRozEntriesAsync(request, receiptTypeId.Value, "Receipt", "receipt", ct);
    }

    [HttpPost("receipt-roz/unsettle")]
    [Idempotent]
    public async Task<IActionResult> UnsettleReceipts([FromBody] UnsettlePaymentRozRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue ||
            !await HasActionAsync(ReceiptRozRoute, "VIEW", ct) || !await HasActionAsync(ReceiptRozRoute, "EDIT", ct))
            return Forbid();

        var authorityError = await GuardRozReverseAuthorityAsync("Receipt", request.PinCode, ct);
        if (authorityError != null) return authorityError;
        if (string.IsNullOrWhiteSpace(request.Reason))
            return BadRequest(ApiResponse<object?>.Fail("A reversal reason is required."));

        var receiptTypeId = await ResolveRoznamchaTypeIdAsync("RECEIPT", ct);
        if (!receiptTypeId.HasValue)
            return BadRequest(ApiResponse<object?>.Fail("Receipt type configuration is missing."));

        try
        {
            var count = await _transactions.ReversePaymentSettlementAsync(receiptTypeId.Value, request.Ids, request.Reason.Trim(), ct);
            return Ok(ApiResponse<object>.Ok(new { unsettledCount = count },
                $"{count} receipt(s) reversed to Approved and removed from bank settlement."));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(ex.Message));
        }
        catch (DbUpdateException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(UnsettleSaveError(ex)));
        }
    }

    private static string UnsettleSaveError(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("held", StringComparison.OrdinalIgnoreCase)
            ? "This bank entry is held and cannot be changed until the settle hold is released. Unsettle again. If it still fails, the hold is still blocking the bank line."
            : message;
    }

    private Task<int?> ResolveRoznamchaTypeIdAsync(string code, CancellationToken ct) =>
        _db.AccountsRoznamchaTypes.AsNoTracking().Where(x => x.IsActive && x.Code == code)
            .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);

    private async Task<IActionResult> UpdateRozGridInline(long id, string route, UpdateRozGridInlineRequest request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "EDIT", ct))
            return Forbid();
        try
        {
            await _transactions.UpdateRozGridInlineAsync(id, request, ct);
            return Ok(ApiResponse<object>.Ok(new { id }, "Entry updated successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    private async Task<IActionResult> GetRozEntry(long id, string typeCode, string route, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "VIEW", ct))
            return Forbid();
        var typeId = await ResolveRoznamchaTypeIdAsync(typeCode, ct);
        var belongsToType = typeId.HasValue && await _db.RoznamchaEntries.AsNoTracking()
            .AnyAsync(x => x.Id == id && x.RoznamchaTypeId == typeId.Value && !x.IsDeleted, ct);
        var row = belongsToType ? await _transactions.GetAsync(id, ct) : null;
        return row is null
            ? NotFound(ApiResponse<object?>.Fail("Transaction was not found."))
            : Ok(ApiResponse<RoznamchaEntryDto>.Ok(row));
    }

    private async Task<IActionResult> UpdateRozEntry(long id, int entryType, SaveRoznamchaEntryRequest request, string route, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "EDIT", ct))
            return Forbid();
        try
        {
            var typeCode = entryType == 1 ? "PAYMENT" : "RECEIPT";
            var typeId = await ResolveRoznamchaTypeIdAsync(typeCode, ct);
            var existing = await _db.RoznamchaEntries.AsNoTracking()
                .Where(x => x.Id == id && x.RoznamchaTypeId == typeId && !x.IsDeleted)
                .Select(x => new { x.EnterStatusId }).SingleOrDefaultAsync(ct);
            if (!typeId.HasValue || existing == null)
                return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
            request.EntryStatusId = existing.EnterStatusId;
            request.IsSettled = false;
            var row = await _transactions.UpdateAsync(id, entryType, request, ct);
            return Ok(ApiResponse<RoznamchaEntryDto>.Ok(row, "Transaction updated successfully."));
        }
        catch (DbUpdateConcurrencyException) { return Conflict(ApiResponse<object?>.Fail("This transaction or its linked transfer changed. Reload before editing again.")); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    private async Task<IActionResult> DeleteRozEntry(long id, string typeCode, string route, DeleteRoznamchaRequest? request, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "DELETE", ct))
            return Forbid();
        var authorizedRozDelete = route is PaymentRozRoute or ReceiptRozRoute;
        if (authorizedRozDelete)
        {
            var processName = typeCode == "RECEIPT" ? "Receipt" : "Payment";
            var authorityError = await GuardRozDeleteAuthorityAsync(processName, request?.PinCode, ct);
            if (authorityError != null) return authorityError;
            if (string.IsNullOrWhiteSpace(request?.Remarks))
                return BadRequest(ApiResponse<object?>.Fail("A deletion reason is required."));
        }
        try
        {
            var typeId = await ResolveRoznamchaTypeIdAsync(typeCode, ct);
            if (!typeId.HasValue || !await _db.RoznamchaEntries.AsNoTracking()
                    .AnyAsync(x => x.Id == id && x.RoznamchaTypeId == typeId.Value && !x.IsDeleted, ct))
                return NotFound(ApiResponse<object?>.Fail("Transaction was not found."));
            await _transactions.SoftDeleteAsync(id, request?.Remarks, ct);
            return Ok(ApiResponse<object?>.Ok(null, "Transaction deleted successfully."));
        }
        catch (DbUpdateConcurrencyException) { return Conflict(ApiResponse<object?>.Fail("This transaction or its linked transfer changed. Reload before deleting again.")); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    private async Task<IActionResult> RestoreRozEntry(long id, string typeCode, string route, CancellationToken ct)
    {
        if (_tenant.IsSuperAdmin || !_tenant.TenantId.HasValue || !await HasActionAsync(route, "EDIT", ct))
            return Forbid();
        try
        {
            var typeId = await ResolveRoznamchaTypeIdAsync(typeCode, ct);
            if (!typeId.HasValue || !await _db.RoznamchaEntries.AsNoTracking()
                    .AnyAsync(x => x.Id == id && x.RoznamchaTypeId == typeId.Value && x.IsDeleted, ct))
                return NotFound(ApiResponse<object?>.Fail("Deleted transaction was not found."));
            await _transactions.RestoreSoftDeletedAsync(id, ct);
            return Ok(ApiResponse<object?>.Ok(new { id }, "Transaction restored successfully."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }

    private async Task<string?> ResolveEntryRouteAsync(long id, CancellationToken ct)
    {
        var code = await (from entry in _db.RoznamchaEntries.AsNoTracking()
                          join type in _db.AccountsRoznamchaTypes.AsNoTracking() on entry.RoznamchaTypeId equals type.Id
                          where entry.Id == id
                          select type.Code).FirstOrDefaultAsync(ct);
        return code?.ToUpperInvariant() switch { "PAYMENT" => PaymentRozRoute, "RECEIPT" => ReceiptRozRoute, _ => RoznamchaUpdateRoute };
    }

    private Task<int?> ResolveEntryStatusIdAsync(string code, CancellationToken ct) =>
        RoznamchaStatusCatalog.Query(_db).Where(x => x.Code == code)
            .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);

    private async Task<int?> ResolveProcessStatusIdAsync(
        string processName,
        int? requestedStatusId,
        IReadOnlyList<string> defaultStatusCodes,
        CancellationToken ct)
    {
        var processStatuses = RoznamchaStatusCatalog.Query(_db, processName);
        if (requestedStatusId.HasValue)
        {
            var allowed = await processStatuses.AnyAsync(x => x.Id == requestedStatusId.Value, ct);
            return allowed ? requestedStatusId : null;
        }

        foreach (var code in defaultStatusCodes)
        {
            var match = await processStatuses.Where(x => x.Code == code)
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(ct);
            if (match.HasValue)
                return match;
        }

        return null;
    }

    private async Task<IActionResult> ProcessSelectedRozEntriesAsync(
        ProcessReceiptRozRequest request,
        int rozTypeId,
        string processName,
        string entryLabel,
        CancellationToken ct)
    {
        var ids = request.Ids.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
            return BadRequest(ApiResponse<object?>.Fail($"Select at least one {entryLabel} row first."));

        var statusId = await ResolveProcessStatusIdAsync(processName, request.EntryStatusId, ["APPROVED", "APPROVE"], ct);
        if (!statusId.HasValue)
            return BadRequest(ApiResponse<object?>.Fail($"Selected status is not configured for {processName} roznamcha."));

        var statusMeta = await RoznamchaStatusCatalog.Query(_db, processName)
            .FirstOrDefaultAsync(x => x.Id == statusId.Value, ct);
        var requiredAction = RozWorkflowAccess.StatusAction(statusMeta?.Code);
        if (requiredAction == null)
            return BadRequest(ApiResponse<object?>.Fail("Use Settle or Delete for this status."));
        if (!await MyRozAuthorities(processName).AnyAsync(a => a.ActionCode == requiredAction, ct))
            return Forbid();
        var processPinError = await GuardRozPinAsync(
            ProcessWorkflowPinRules.RozProcessCode(processName), requiredAction, request.PinCode, ct);
        if (processPinError != null) return processPinError;

        var tenantId = _tenant.RequiredTenantId;
        var entries = await _db.RoznamchaEntries
            .Where(x => ids.Contains(x.Id) && !x.IsDeleted && x.RoznamchaTypeId == rozTypeId && x.TenantId == tenantId)
            .ToListAsync(ct);
        if (entries.Count == 0)
            return BadRequest(ApiResponse<object?>.Fail($"None of the selected {entryLabel}s could be processed (deleted or wrong type)."));

        var missing = ids.Except(entries.Select(x => x.Id)).Count();
        var useApproveWorkflow = requiredAction == "APPROVE";
        var processedCount = 0;
        var autoSettledCount = 0;
        var skippedAlreadyApproved = 0;
        var failures = new List<string>();

        foreach (var entry in entries)
        {
            var label = entry.Ref ?? entry.Id.ToString();
            if (entry.IsSettled || await _transactions.HasActiveSettlementAsync(entry.Id, ct))
            {
                failures.Add(
                    $"{label} is still settled with a bank statement. Use Unsettle first, then Process again.");
                continue;
            }

            if (useApproveWorkflow)
            {
                // Imported flags can disagree with the current process status.
                if (entry.IsApproved && entry.EnterStatusId == statusId)
                {
                    skippedAlreadyApproved++;
                    continue;
                }

                try
                {
                    var approved = await _transactions.ApproveAsync(entry.Id, ct, request.Comments);
                    if (approved.IsSettled) autoSettledCount++;
                    processedCount++;
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Conflict(ApiResponse<object?>.Fail($"{processedCount} approved. {label} or its bank line changed. Refresh before retrying."));
                }
                catch (InvalidOperationException ex)
                {
                    failures.Add($"{label}: {ex.Message}");
                }
                catch (KeyNotFoundException ex)
                {
                    failures.Add($"{label}: {ex.Message}");
                }

                continue;
            }

            try
            {
                await _transactions.UpdateStatusAsync(entry.Id, new UpdateRoznamchaStatusRequest
                {
                    EntryStatusId = statusId,
                    Remarks = request.Comments
                }, ct);
                processedCount++;
            }
            catch (InvalidOperationException ex)
            {
                failures.Add($"{label}: {ex.Message}");
            }
            catch (KeyNotFoundException ex)
            {
                failures.Add($"{label}: {ex.Message}");
            }
        }

        if (processedCount == 0 && failures.Count == 0 && skippedAlreadyApproved == 0)
            return BadRequest(ApiResponse<object?>.Fail($"None of the selected {entryLabel}s could be processed."));

        if (processedCount == 0 && failures.Count > 0)
            return BadRequest(ApiResponse<object?>.Fail(failures[0]));

        var message = $"{processedCount} {entryLabel}(s) processed successfully.";
        if (useApproveWorkflow)
            message = $"{processedCount} {entryLabel}(s) approved. {autoSettledCount} auto-settled, {processedCount - autoSettledCount} remain Approved.";
        if (skippedAlreadyApproved > 0)
            message += $" {skippedAlreadyApproved} row(s) were already Approved and were skipped.";
        if (failures.Count > 0)
            message += $" {failures.Count} row(s) could not be processed: {failures[0]}";
        if (missing > 0)
            message += $" {missing} selected row(s) were not found.";

        return Ok(ApiResponse<object>.Ok(
            new { processedCount, autoSettledCount, skippedCount = missing + skippedAlreadyApproved, failureCount = failures.Count },
            message));
    }

    private async Task<IActionResult> SettleRozEntriesAsync(
        SettleReceiptRozRequest request,
        int rozTypeId,
        string processName,
        string entryLabel,
        CancellationToken ct)
    {
        if (!await MyRozAuthorities(processName).AnyAsync(a => a.ActionCode == "SETTLE", ct))
            return Forbid();
        var settlePinError = await GuardRozPinAsync(
            ProcessWorkflowPinRules.RozProcessCode(processName), "SETTLE", request.PinCode, ct);
        if (settlePinError != null) return settlePinError;
        var selectedIds = request.Ids.Where(id => id > 0).Distinct().ToList();
        if (request.Ids.Count > 0 && selectedIds.Count == 0)
            return BadRequest(ApiResponse<object?>.Fail("Select a valid entry before settling."));
        if (selectedIds.Count == 0 && request.DateTo < request.DateFrom)
            return BadRequest(ApiResponse<object?>.Fail("Date To must be on or after Date From."));

        RoznamchaBankSettlementResult result;
        try
        {
            result = await _transactions.SettleWithBankMatchAsync(
                rozTypeId,
                processName,
                selectedIds.Count > 0 ? selectedIds : null,
                request.DateFrom,
                request.DateTo,
                request.Comments,
                ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(ApiResponse<object?>.Fail("A bank line or entry changed. Refresh and retry pending entries."));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse<object?>.Fail(ex.Message));
        }

        if (result.EligibleCount == 0)
            return BadRequest(ApiResponse<object?>.Fail(result.Summary));

        if (result.MatchedCount == 0)
            return BadRequest(ApiResponse<object?>.Fail(result.Summary));

        var scopeLabel = selectedIds.Count > 0 ? "selected" : "date range";
        var message = $"{result.MatchedCount} {entryLabel}(s) settled with bank match ({scopeLabel}). {result.Summary}";
        return Ok(ApiResponse<object>.Ok(new
        {
            settledCount = result.MatchedCount,
            eligibleCount = result.EligibleCount,
            unmatchedCount = result.UnmatchedCount
        }, message));
    }

    private async Task<bool> HasActionAsync(string route, string action, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        if (TenantPermissionService.IsSuperAdmin(User)) return true;
        var routes = route == "/accounts/show-record"
            ? new[] { route, "/accounts/hidden-records", "Roznamcha/ShowHiddenRecords" }
            : new[] { route };
        if (TenantPermissionService.IsTenantAdmin(User))
            return await _tenantPermissions.HasMenuRouteAsync(User, routes, action, ct);
        if (!_tenant.TenantId.HasValue) return false;
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return false;
        var staffId = await _db.Persons.AsNoTracking()
            .Where(x => x.IdentityUserId == userId && x.Staff != null)
            .Select(x => (Guid?)x.Staff!.StaffId)
            .FirstOrDefaultAsync(CancellationToken.None);
        if (!staffId.HasValue) return false;
        var menuIds = await _db.Menus.AsNoTracking()
            .Where(x => x.IsActive && routes.Contains(x.Route))
            .Select(x => x.Id)
            .ToListAsync(CancellationToken.None);
        if (menuIds.Count == 0) return false;
        var normalized = action.Trim().ToUpperInvariant();
        foreach (var mId in menuIds)
        {
            if (normalized == "VIEW" && await _rbac.HasAccessAsync(staffId.Value, $"MENU_{mId}"))
                return true;
            if (await _rbac.HasAccessAsync(staffId.Value, $"MENU_{mId}_{normalized}"))
                return true;
        }
        return false;
    }

    private async Task<IActionResult?> GuardRozDeleteAuthorityAsync(string processName, string? pinCode, CancellationToken ct)
    {
        var authority = await MyRozAuthorities(processName).SingleOrDefaultAsync(row => row.ActionCode == "DELETE", ct);
        if (authority == null)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = $"Delete is not assigned to you in Workflow Authorities > {processName} Roz > Delete."
            });
        var pin = await ProcessWorkflowPinRules.CheckAsync(
            _db, _tenant.RequiredTenantId, User.FindFirstValue(ClaimTypes.NameIdentifier),
            RozWorkflowAccess.Module(processName), "DELETE", pinCode, $"{processName} Roz Delete", ct);
        return pin.Allowed ? null : StatusCode(pin.StatusCode, new { message = pin.Message });
    }

    private async Task<IActionResult?> GuardRozReverseAuthorityAsync(string processName, string? pinCode, CancellationToken ct)
    {
        var authority = await MyRozAuthorities(processName).SingleOrDefaultAsync(row => row.ActionCode == "UNSETTLE", ct);
        if (authority == null)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = $"Unsettle is not assigned to you in Workflow Authorities > {processName} Roz > Unsettle."
            });
        var pin = await ProcessWorkflowPinRules.CheckAsync(
            _db, _tenant.RequiredTenantId, User.FindFirstValue(ClaimTypes.NameIdentifier),
            RozWorkflowAccess.ReverseModule(processName), "UNSETTLE", pinCode, $"{processName} Roz Reverse", ct);
        return pin.Allowed ? null : StatusCode(pin.StatusCode, new { message = pin.Message });
    }

    private async Task<IActionResult?> GuardRozPinAsync(string processCode, string actionCode, string? pinCode, CancellationToken ct)
    {
        var label = $"{processCode.Replace('_', ' ')} {actionCode}";
        var pin = await ProcessWorkflowPinRules.CheckAsync(
            _db, _tenant.RequiredTenantId, User.FindFirstValue(ClaimTypes.NameIdentifier),
            processCode, actionCode, pinCode, label, ct);
        return pin.Allowed ? null : StatusCode(pin.StatusCode, ApiResponse<object?>.Fail(pin.Message ?? "PIN verification failed."));
    }
}

public sealed class ProcessReceiptRozRequest
{
    public List<long> Ids { get; set; } = [];
    public int? EntryStatusId { get; set; }
    public string? Comments { get; set; }
    public string? PinCode { get; set; }
}

public sealed class SettleReceiptRozRequest
{
    public List<long> Ids { get; set; } = [];
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public int? EntryStatusId { get; set; }
    public string? Comments { get; set; }
    public string? PinCode { get; set; }
}

public sealed class UnsettlePaymentRozRequest
{
    public List<long> Ids { get; set; } = [];
    public string? PinCode { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class LinkLibraryDocumentsRequest
{
    public List<long> LibraryDocumentIds { get; set; } = [];
}
