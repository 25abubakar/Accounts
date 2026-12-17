using System.Security.Claims;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Services.Interfaces;
using Accounts.Services.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Controllers;

[ApiController]
[Authorize]
[Route("api/billing-services")]
public sealed class BillingServicesController : ControllerBase
{
    private const string ReProcessMenuRoute      = "/billing-services/re-process";
    private const string CptsProcessedMenuRoute  = "/billing-services/cpts-processed";
    private const string ArReportMenuRoute        = "/billing-services/ar-report";
    private const string CallListMenuRoute        = "/billing-services/call-list";
    private const string ClosedListMenuRoute      = "/billing-services/closed-list";
    private const string MasterListMenuRoute      = "/billing-services/master-list";
    private const string MicsReportMenuRoute      = "/billing-services/mics-report";
    private const string ClaimMasterListMenuRoute = "/billing-services/claim-master-list";
    private const string StatusRulesMenuRoute     = "/billing-services/status-rules";
    private const string CodeUsageMenuRoute       = "/billing-services/code-usage";

    private readonly ApplicationDbContext _db;
    private readonly ITenantService _tenant;
    private readonly TenantPermissionService _tenantPermissions;
    private readonly RbacService _rbac;
    private readonly IBillingServicesService _billingServices;
    private readonly IBillingServicesWorkflowService _workflow;
    private readonly IBillingClaimsService _claims;

    public BillingServicesController(
        ApplicationDbContext db,
        ITenantService tenant,
        TenantPermissionService tenantPermissions,
        RbacService rbac,
        IBillingServicesService billingServices,
        IBillingServicesWorkflowService workflow,
        IBillingClaimsService claims)
    {
        _db = db;
        _tenant = tenant;
        _tenantPermissions = tenantPermissions;
        _rbac = rbac;
        _billingServices = billingServices;
        _workflow = workflow;
        _claims = claims;
    }

    private string? UserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    private static readonly int[] CallListWorkflowStatusIds =
    [
        1074, 1072, 1048, 1075, 1076, 19, 1077, 1078, 1079, 1085, 1091, 1090
    ];

    private async Task<bool> HasAnyCodeLogViewAsync(CancellationToken ct)
    {
        foreach (var route in new[]
                 {
                     ReProcessMenuRoute, CallListMenuRoute, ClosedListMenuRoute, CptsProcessedMenuRoute
                 })
        {
            if (await HasActionAsync(route, "VIEW", ct))
                return true;
        }

        return false;
    }

    private async Task<bool> HasApptPaymentDetailsViewAsync(CancellationToken ct)
    {
        foreach (var route in new[]
                 {
                     ReProcessMenuRoute, CptsProcessedMenuRoute, CallListMenuRoute, ClosedListMenuRoute,
                     MasterListMenuRoute, ClaimMasterListMenuRoute, ArReportMenuRoute, MicsReportMenuRoute
                 })
        {
            if (await HasActionAsync(route, "VIEW", ct))
                return true;
        }

        return false;
    }

    private async Task<bool> HasActionAsync(string route, string action, CancellationToken ct)
    {
        if (TenantPermissionService.IsSuperAdmin(User)) return true;
        if (TenantPermissionService.IsTenantAdmin(User))
            return await _tenantPermissions.HasMenuRouteAsync(User, [route], action, ct);
        if (!_tenant.TenantId.HasValue) return false;
        var userId = UserId();
        if (string.IsNullOrWhiteSpace(userId)) return false;
        var staffId = await _db.Persons.AsNoTracking()
            .Where(x => x.IdentityUserId == userId && x.Staff != null)
            .Select(x => (Guid?)x.Staff!.StaffId)
            .FirstOrDefaultAsync(ct);
        if (!staffId.HasValue) return false;
        var menuId = await _db.Menus.AsNoTracking()
            .Where(x => x.IsActive && x.Route == route)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct);
        if (!menuId.HasValue) return false;
        var normalized = action.Trim().ToUpperInvariant();
        if (normalized == "VIEW" && await _rbac.HasAccessAsync(staffId.Value, $"MENU_{menuId.Value}"))
            return true;
        return await _rbac.HasAccessAsync(staffId.Value, $"MENU_{menuId.Value}_{normalized}");
    }

    // ── Child 1: Re Process ────────────────────────────────────────────────────
    [HttpGet("re-process")]
    public async Task<IActionResult> GetReProcess([FromQuery] DateOnly? dateTo, CancellationToken ct)
    {
        if (!await HasActionAsync(ReProcessMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListReProcessAsync(tenantId, dateTo, ct);
        return Ok(data);
    }

    [HttpGet("re-process/appt-amount-details")]
    public async Task<IActionResult> GetReProcessApptAmountDetails([FromQuery] int apptId, CancellationToken ct)
    {
        if (!await HasApptPaymentDetailsViewAsync(ct)) return Forbid();
        if (apptId <= 0) return Ok(Array.Empty<BillingReProcessApptAmountApiRow>());
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListReProcessApptAmountDetailsAsync(tenantId, apptId, ct);
        return Ok(data);
    }

    [HttpGet("re-process/claim-documents")]
    public async Task<IActionResult> GetReProcessClaimDocuments([FromQuery] int claimId, CancellationToken ct)
    {
        if (!await HasApptPaymentDetailsViewAsync(ct)) return Forbid();
        if (claimId <= 0) return Ok(Array.Empty<BillingClaimDocumentRowDto>());
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _claims.GetClaimDocumentsAsync(tenantId, claimId, ct);
        return Ok(data);
    }

    [HttpGet("re-process/status-options")]
    public async Task<IActionResult> GetReProcessStatusOptions(CancellationToken ct)
    {
        if (!await HasActionAsync(ReProcessMenuRoute, "VIEW", ct)) return Forbid();
        var data = await _billingServices.ListWorkflowStatusOptionsAsync("REPROCESS", ct);
        return Ok(data);
    }

    // ── Child 2: CPTs Processed ────────────────────────────────────────────────
    [HttpGet("cpts-processed")]
    public async Task<IActionResult> GetCptsProcessed([FromQuery] DateOnly? dateTo, CancellationToken ct)
    {
        if (!await HasActionAsync(CptsProcessedMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListCptsProcessedAsync(tenantId, dateTo, ct);
        return Ok(data);
    }

    // ── Child 3: AR Report ─────────────────────────────────────────────────────
    [HttpGet("ar-report")]
    public async Task<IActionResult> GetArReport([FromQuery] DateOnly? dateTo, CancellationToken ct)
    {
        if (!await HasActionAsync(ArReportMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListArReportAsync(tenantId, dateTo, ct);
        return Ok(data);
    }

    // ── Child 4: Call List ─────────────────────────────────────────────────────
    [HttpGet("call-list")]
    public async Task<IActionResult> GetCallList(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (!await HasActionAsync(CallListMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListCallListAsync(tenantId, dateFrom, dateTo, ct);
        return Ok(data);
    }

    [HttpGet("call-list/status-options")]
    public async Task<IActionResult> GetCallListStatusOptions(CancellationToken ct)
    {
        if (!await HasActionAsync(CallListMenuRoute, "VIEW", ct)) return Forbid();
        var all = await _billingServices.ListStatusOptionsAsync(ct);
        var allowed = CallListWorkflowStatusIds.ToHashSet();
        return Ok(all.Where(x => allowed.Contains(x.Id)).ToList());
    }

    // ── Child 5: Closed List ───────────────────────────────────────────────────
    [HttpGet("closed-list")]
    public async Task<IActionResult> GetClosedList(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (!await HasActionAsync(ClosedListMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListClosedListAsync(tenantId, dateFrom, dateTo, ct);
        return Ok(data);
    }

    // ── Child 6: Master List ───────────────────────────────────────────────────
    [HttpGet("master-list")]
    public async Task<IActionResult> GetMasterList(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (!await HasActionAsync(MasterListMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListMasterListAsync(tenantId, dateFrom, dateTo, ct);
        return Ok(data);
    }

    // ── Child 8: Mics Report ───────────────────────────────────────────────────
    [HttpGet("mics-report")]
    public async Task<IActionResult> GetMicsReport(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (!await HasActionAsync(MicsReportMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListMicsReportAsync(tenantId, dateFrom, dateTo, ct);
        return Ok(data);
    }

    // ── Child 9: Claim Master List ─────────────────────────────────────────────
    [HttpGet("claim-master-list")]
    public async Task<IActionResult> GetClaimMasterList(
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (!await HasActionAsync(ClaimMasterListMenuRoute, "VIEW", ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListClaimMasterListAsync(tenantId, dateFrom, dateTo, ct);
        return Ok(data);
    }

    // ── Child 10: Status Rules (CRUD) ──────────────────────────────────────────
    [HttpGet("status-rules")]
    public async Task<IActionResult> GetStatusRules(CancellationToken ct)
    {
        if (!await HasActionAsync(StatusRulesMenuRoute, "VIEW", ct)) return Forbid();
        var data = await _billingServices.ListStatusRulesAsync(ct);
        return Ok(data);
    }

    [HttpGet("status-rules/options")]
    public async Task<IActionResult> GetStatusOptions(CancellationToken ct)
    {
        if (!await HasActionAsync(StatusRulesMenuRoute, "VIEW", ct)) return Forbid();
        var data = await _billingServices.ListStatusOptionsAsync(ct);
        return Ok(data);
    }

    [HttpPost("status-rules")]
    public async Task<IActionResult> SaveStatusRule(
        [FromBody] BillingStatusRuleSaveRequestDto request,
        CancellationToken ct)
    {
        var action = request.Id > 0 ? "EDIT" : "ADD";
        if (!await HasActionAsync(StatusRulesMenuRoute, action, ct)) return Forbid();
        var userName = User.Identity?.Name;
        var result = await _billingServices.SaveStatusRuleAsync(request, userName, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpDelete("status-rules/{id:int}")]
    public async Task<IActionResult> DeleteStatusRule(int id, CancellationToken ct)
    {
        if (!await HasActionAsync(StatusRulesMenuRoute, "DELETE", ct)) return Forbid();
        var userName = User.Identity?.Name;
        var result = await _billingServices.DeleteStatusRuleAsync(id, userName, ct);
        return result.Success ? Ok(result) : NotFound(result);
    }

    // ── Child 11: Code Usage ───────────────────────────────────────────────────
    [HttpGet("code-usage")]
    public async Task<IActionResult> GetCodeUsage(
        [FromQuery] string? code,
        [FromQuery] DateOnly? dateFrom,
        [FromQuery] DateOnly? dateTo,
        CancellationToken ct)
    {
        if (!await HasActionAsync(CodeUsageMenuRoute, "VIEW", ct)) return Forbid();
        if (string.IsNullOrWhiteSpace(code))
            return Ok(Array.Empty<BillingCodeUsageRowDto>());
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _billingServices.ListCodeUsageAsync(tenantId, code.Trim(), dateFrom, dateTo, ct);
        return Ok(data);
    }

    // ── Legacy workflow (ClaimController parity) ───────────────────────────────

    [HttpGet("code-status-logs")]
    public async Task<IActionResult> GetCodeStatusLogs(
        [FromQuery] int apptCodeId,
        [FromQuery] int? paymentId,
        [FromQuery] int? claimId,
        CancellationToken ct)
    {
        if (!await HasAnyCodeLogViewAsync(ct)) return Forbid();
        var tenantId = _tenant.TenantId ?? 0;
        var data = await _workflow.ListCodeStatusLogsAsync(tenantId, apptCodeId, paymentId, claimId, ct);
        return Ok(data);
    }

    [HttpPost("re-process/log")]
    public async Task<IActionResult> AddReProcessLog([FromBody] BillingCodeWorkflowRequest request, CancellationToken ct)
    {
        if (!await HasActionAsync(ReProcessMenuRoute, "EDIT", ct)) return Forbid();
        var result = await _workflow.AddReProcessCodeLogAsync(_tenant.TenantId ?? 0, request, User.Identity?.Name, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("call-list/log")]
    public async Task<IActionResult> AddCallListLog([FromBody] BillingCodeWorkflowRequest request, CancellationToken ct)
    {
        if (!await HasActionAsync(CallListMenuRoute, "EDIT", ct)) return Forbid();
        var result = await _workflow.AddCallProcessCodeLogAsync(_tenant.TenantId ?? 0, request, User.Identity?.Name, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("closed-list/log")]
    public async Task<IActionResult> AddClosedListLog([FromBody] BillingCodeWorkflowRequest request, CancellationToken ct)
    {
        if (!await HasActionAsync(ClosedListMenuRoute, "EDIT", ct)) return Forbid();
        var result = await _workflow.AddClosedCodeLogAsync(_tenant.TenantId ?? 0, request, User.Identity?.Name, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("cpts-processed/log")]
    public async Task<IActionResult> AddClearedLog([FromBody] BillingClearedWorkflowRequest request, CancellationToken ct)
    {
        if (!await HasActionAsync(CptsProcessedMenuRoute, "EDIT", ct)) return Forbid();
        var result = await _workflow.AddClearedCodeLogAsync(_tenant.TenantId ?? 0, request, User.Identity?.Name, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("manual-payment")]
    public async Task<IActionResult> AddManualPayment([FromBody] BillingManualPaymentRequest request, CancellationToken ct)
    {
        if (!await HasActionAsync(CptsProcessedMenuRoute, "ADD", ct)) return Forbid();
        var result = await _workflow.AddManualPaymentAsync(_tenant.TenantId ?? 0, request, User.Identity?.Name, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("mark-ar")]
    public async Task<IActionResult> MarkAr([FromBody] BillingMarkArRequest request, CancellationToken ct)
    {
        if (!await HasActionAsync(ArReportMenuRoute, "EDIT", ct)) return Forbid();
        var result = await _workflow.MarkClaimArAsync(_tenant.TenantId ?? 0, request.ClaimIds, request.IsAr, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }
}
