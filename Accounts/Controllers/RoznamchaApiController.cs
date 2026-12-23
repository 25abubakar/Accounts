using System.Security.Claims;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Idempotency;
using Accounts.Services.Interfaces;
using Accounts.Services.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Controllers;

[ApiController]
[Authorize]
[Produces("application/json")]
[Route("api/roznamcha")]
public sealed class RoznamchaApiController(IRoznamchaService service, ILibraryService library,
    ApplicationDbContext db, ITenantService tenant, TenantPermissionService permissions) : ControllerBase
{
    [HttpGet("payments")]
    public async Task<IActionResult> Payments([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<RoznamchaEntryDto>>.Ok(await service.ListAsync(1, dateFrom, dateTo, ct)));

    [HttpPost("payments")]
    [Idempotent]
    public Task<IActionResult> CreatePayment([FromBody] CreateRoznamchaPaymentRequest request, CancellationToken ct) => Create(1, request, ct);

    [HttpPut("payments/{id:long}")]
    public Task<IActionResult> UpdatePayment(long id, [FromBody] CreateRoznamchaPaymentRequest request, CancellationToken ct) => Update(id, 1, request, ct);

    [HttpDelete("payments/{id:long}")]
    public Task<IActionResult> DeletePayment(long id, CancellationToken ct) => Delete(id, ct);

    [HttpGet("receipts")]
    public async Task<IActionResult> Receipts([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<RoznamchaEntryDto>>.Ok(await service.ListAsync(2, dateFrom, dateTo, ct)));

    [HttpPost("receipts")]
    [Idempotent]
    public Task<IActionResult> CreateReceipt([FromBody] CreateRoznamchaReceiptRequest request, CancellationToken ct) => Create(2, request, ct);

    [HttpPut("receipts/{id:long}")]
    public Task<IActionResult> UpdateReceipt(long id, [FromBody] CreateRoznamchaReceiptRequest request, CancellationToken ct) => Update(id, 2, request, ct);

    [HttpDelete("receipts/{id:long}")]
    public Task<IActionResult> DeleteReceipt(long id, CancellationToken ct) => Delete(id, ct);

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var row = await service.GetAsync(id, ct);
        return row == null ? NotFound(ApiResponse<object?>.Fail("Transaction was not found.")) : Ok(ApiResponse<RoznamchaEntryDto>.Ok(row));
    }

    [HttpPut("{id:long}/status")]
    public async Task<IActionResult> Status(long id, [FromBody] UpdateRoznamchaStatusRequest request, CancellationToken ct)
    {
        if (request.IsSettled.HasValue)
            return BadRequest(ApiResponse<object?>.Fail("Use the bank settlement workflow."));
        var action = "PROCESS";
        if (request.EntryStatusId.HasValue)
        {
            var code = await RoznamchaStatusCatalog.Query(db).Where(x => x.Id == request.EntryStatusId)
                .Select(x => x.Code).FirstOrDefaultAsync(ct);
            action = RozWorkflowAccess.StatusAction(code);
            if (action == null) return BadRequest(ApiResponse<object?>.Fail("Invalid workflow status."));
        }
        if (!await CanChangeStatus(id, action, ct)) return Forbid();
        var pinError = await GuardPinAsync(id, action, request.PinCode, ct);
        if (pinError != null) return pinError;
        return await Run(async () => ApiResponse<RoznamchaEntryDto>.Ok(await service.UpdateStatusAsync(id, request, ct), "Transaction status updated successfully."));
    }

    [HttpPost("{id:long}/approve")]
    [Idempotent]
    public async Task<IActionResult> Approve(long id, [FromBody] UpdateRoznamchaStatusRequest? request, CancellationToken ct)
    {
        if (!await CanChangeStatus(id, "APPROVE", ct)) return Forbid();
        var pinError = await GuardPinAsync(id, "APPROVE", request?.PinCode, ct);
        if (pinError != null) return pinError;
        return await Run(async () => ApiResponse<RoznamchaEntryDto>.Ok(await service.ApproveAsync(id, ct), "Transaction approved successfully."));
    }

    private async Task<IActionResult?> GuardPinAsync(long id, string action, string? pinCode, CancellationToken ct)
    {
        var type = await db.RoznamchaEntries.AsNoTracking().Where(x => x.Id == id && !x.IsDeleted)
            .Select(x => x.RoznamchaTypeId).SingleOrDefaultAsync(ct);
        var module = await RoznamchaStatusCatalog.ProcessForEntryAsync(db, type, ct);
        if (module == null) return null;
        var pin = await ProcessWorkflowPinRules.CheckAsync(
            db, tenant.RequiredTenantId, User.FindFirstValue(ClaimTypes.NameIdentifier),
            ProcessWorkflowPinRules.RozProcessCode(module), action, pinCode, $"{module} Roz {action}", ct);
        return pin.Allowed ? null : StatusCode(pin.StatusCode, ApiResponse<object?>.Fail(pin.Message ?? "PIN verification failed."));
    }

    private async Task<bool> CanChangeStatus(long id, string action, CancellationToken ct)
    {
        if (tenant.IsSuperAdmin || !tenant.TenantId.HasValue) return false;
        var type = await db.RoznamchaEntries.AsNoTracking().Where(x => x.Id == id && !x.IsDeleted)
            .Select(x => x.RoznamchaTypeId).SingleOrDefaultAsync(ct);
        var module = await RoznamchaStatusCatalog.ProcessForEntryAsync(db, type, ct);
        if (module == null) return false;
        var route = module == "Payment" ? "/accounts/payment-roz" : "/accounts/receipt-roz";
        return await permissions.HasMenuRouteAsync(User, [route], "VIEW", ct)
            && await RozWorkflowAccess.Assigned(db, tenant.RequiredTenantId, User.FindFirstValue(ClaimTypes.NameIdentifier), module)
                .AnyAsync(row => row.ActionCode == action, ct);
    }

    [HttpPost("{id:long}/attachments")]
    [Consumes("multipart/form-data")]
    public Task<IActionResult> AddAttachment(long id, [FromForm] UploadAccountsFileRequest request, CancellationToken ct) =>
        Run(async () => ApiResponse<EntryAttachmentDto>.Ok(await service.AddAttachmentAsync(id, request.File, request.Remarks, ct), "Attachment uploaded successfully."));

    [HttpPost("entry/{id:long}/attachments")]
    [Consumes("multipart/form-data")]
    public Task<IActionResult> AddEntryAttachment(long id, [FromForm] UploadAccountsFileRequest request, CancellationToken ct) =>
        Run(async () => ApiResponse<EntryAttachmentDto>.Ok(await service.AddAttachmentAsync(id, request.File, request.Remarks, ct), "Attachment uploaded successfully."));

    [HttpGet("{id:long}/attachments")]
    public Task<IActionResult> Attachments(long id, CancellationToken ct) =>
        Run(async () => ApiResponse<IReadOnlyList<EntryAttachmentDto>>.Ok(await service.ListAttachmentsAsync(id, ct)));

    [HttpGet("entry/{id:long}/attachments")]
    public Task<IActionResult> EntryAttachments(long id, CancellationToken ct) =>
        Run(async () => ApiResponse<IReadOnlyList<EntryAttachmentDto>>.Ok(await service.ListAttachmentsAsync(id, ct)));

    [HttpGet("entry/{id:long}/library-documents")]
    public Task<IActionResult> ListLibraryDocuments(long id, CancellationToken ct) =>
        Run(async () => ApiResponse<IReadOnlyList<LibraryDocumentLinkDto>>.Ok(await service.ListLibraryDocumentsAsync(id, ct)));

    [HttpGet("entry/{id:long}/library-documents/picker")]
    public async Task<IActionResult> PickerLibraryDocuments(
        long id, [FromQuery] string? search, [FromQuery] int? typeId, [FromQuery] int? subTypeId,
        [FromQuery] int take = 30, CancellationToken ct = default) =>
        Ok(ApiResponse<IReadOnlyList<LibraryPickerItemDto>>.Ok(
            await library.SearchDocumentsAsync(search, typeId, subTypeId, take, ct)));

    [HttpPost("entry/{id:long}/library-documents")]
    public Task<IActionResult> LinkLibraryDocuments(long id, [FromBody] LinkLibraryDocumentsRequest request, CancellationToken ct) =>
        Run(async () => ApiResponse<IReadOnlyList<LibraryDocumentLinkDto>>.Ok(
            await service.LinkLibraryDocumentsAsync(id, request.LibraryDocumentIds, ct), "Library document(s) linked successfully."));

    [HttpDelete("entry/{id:long}/library-documents/{documentId:long}")]
    public Task<IActionResult> UnlinkLibraryDocument(long id, long documentId, CancellationToken ct) =>
        Run(async () => { await service.UnlinkLibraryDocumentAsync(id, documentId, ct); return ApiResponse<object?>.Ok(null, "Library document unlinked successfully."); });

    [HttpGet("entry/{id:long}/library-documents/{documentId:long}/download")]
    public async Task<IActionResult> DownloadLibraryDocument(long id, long documentId, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        var file = await library.GetDocumentFileAsync(documentId, activeOnly: true, ct: ct);
        if (file == null || !System.IO.File.Exists(file.Value.Path))
            return NotFound(ApiResponse<object?>.Fail("Library document file was not found."));
        return inline
            ? PhysicalFile(file.Value.Path, file.Value.ContentType, enableRangeProcessing: true)
            : PhysicalFile(file.Value.Path, file.Value.ContentType, file.Value.FileName, enableRangeProcessing: true);
    }

    [HttpGet("attachments/{attachmentId:long}/download")]
    public async Task<IActionResult> Download(long attachmentId, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        var file = await service.OpenAttachmentAsync(attachmentId, ct);
        if (file == null) return NotFound(ApiResponse<object?>.Fail("Attachment was not found."));
        return inline
            ? File(file.Value.Stream, file.Value.ContentType)
            : File(file.Value.Stream, file.Value.ContentType, file.Value.FileName);
    }

    [HttpDelete("attachments/{attachmentId:long}")]
    public Task<IActionResult> DeleteAttachment(long attachmentId, CancellationToken ct) =>
        Run(async () => { await service.DeleteAttachmentAsync(attachmentId, ct); return ApiResponse<object?>.Ok(null, "Attachment deleted successfully."); });

    private Task<IActionResult> Create(int type, SaveRoznamchaEntryRequest request, CancellationToken ct)
    {
        request.EntryStatusId = null;
        request.IsSettled = false;
        return Run(async () => ApiResponse<RoznamchaEntryDto>.Ok(await service.CreateAsync(type, request, ct), type == 1 ? "Payment added successfully." : "Receipt added successfully."));
    }

    private async Task<IActionResult> Update(long id, int type, SaveRoznamchaEntryRequest request, CancellationToken ct)
    {
        request.EntryStatusId = await db.RoznamchaEntries.AsNoTracking().Where(x => x.Id == id)
            .Select(x => x.EnterStatusId).SingleOrDefaultAsync(ct);
        request.IsSettled = false;
        return await Run(async () => ApiResponse<RoznamchaEntryDto>.Ok(await service.UpdateAsync(id, type, request, ct), "Transaction updated successfully."));
    }

    private Task<IActionResult> Delete(long id, CancellationToken ct) =>
        Run(async () => { await service.SoftDeleteAsync(id, null, ct); return ApiResponse<object?>.Ok(null, "Transaction deleted successfully."); });

    private async Task<IActionResult> Run<T>(Func<Task<ApiResponse<T>>> action)
    {
        try { return Ok(await action()); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse<object?>.Fail(ex.Message)); }
    }
}
