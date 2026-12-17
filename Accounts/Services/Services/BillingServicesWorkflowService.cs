using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>Legacy LTAccount ClaimController / PatientService billing-services write paths.</summary>
public sealed class BillingServicesWorkflowService : IBillingServicesWorkflowService
{
    private const int BillingProcessId = 20;
    private const int VerifyCloseStatusId = 1085;
    private const int ReProcessStatusId = 1050;
    private const int ReProcessCompletedStatusId = 1095;

    private readonly ApplicationDbContext _db;

    public BillingServicesWorkflowService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<BillingCodeStatusLogRowDto>> ListCodeStatusLogsAsync(
        int tenantId,
        int apptCodeId,
        int? paymentId,
        int? claimId,
        CancellationToken ct = default)
    {
        var storedProcedureRows = await SpListQuery.ExecAsync<BillingCodeStatusLogSpRow>(
            _db,
            "EXEC dbo.usp_Billing_CodeStatusLog_List @TenantId, @ApptCodeId, @PaymentId",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Int("@ApptCodeId", apptCodeId),
            SpListQuery.IntNullable("@PaymentId", paymentId));
        var rows = storedProcedureRows.Select(x => new BillingCodeStatusLogRowDto
        {
            Id = x.Id,
            ApptCodeId = x.ApptCodeId,
            PaymentId = x.PaymentId,
            StatusId = x.StatusId,
            StatusName = x.StatusName,
            Remarks = x.Remarks,
            RemindDate = x.RemindDate,
            CreatedBy = x.CreatedBy,
            CreatedDate = x.CreatedDate,
            StatusColorCode = x.StatusColorCode,
            StatusFontColor = x.StatusFontColor
        }).ToList();

        if (claimId is > 0)
        {
            var documentRows = await _db.BillingClaimEobDocs.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ClaimId == claimId && x.Attachment != null)
                .OrderByDescending(x => x.CreatedDate)
                .ThenByDescending(x => x.Id)
                .ToListAsync(ct);
            var documents = documentRows.Select(x => new BillingCodeStatusLogRowDto
                {
                    Id = -x.Id,
                    ApptCodeId = apptCodeId,
                    PaymentId = paymentId ?? 0,
                    StatusName = "Attachment",
                    Remarks = x.EobCheckNo,
                    CreatedDate = x.CreatedDate ?? ParseLoadDate(x.UploadDate),
                    IsDocument = true,
                    Attachment = x.Attachment
                })
                .ToList();
            rows.AddRange(documents);
            rows = rows.OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).ToList();
        }

        return rows;
    }

    public async Task<BillingServiceActionResultDto> AddReProcessCodeLogAsync(
        int tenantId,
        BillingCodeWorkflowRequest request,
        string? userName,
        CancellationToken ct = default)
    {
        if (request.ApptCodeId <= 0 || request.PaymentId <= 0 || !request.StatusId.HasValue)
            return Fail("Code, payment row, and status are required.");

        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            var anchor = await LoadPaymentAsync(tenantId, request.ApptCodeId, request.PaymentId, ct);
            if (anchor == null)
                return Fail("Payment row not found.");

            var peerRows = await _db.BillingPaymentRows
                .Where(x => x.TenantId == tenantId
                            && x.ApptCodeId == anchor.ApptCodeId
                            && x.EobStatusId == ReProcessStatusId)
                .ToListAsync(ct);

            var loadCutoff = ParseLoadDate(anchor.LoadDate);
            if (loadCutoff.HasValue)
                peerRows = peerRows.Where(x =>
                {
                    var ld = ParseLoadDate(x.LoadDate);
                    return ld == null || ld <= loadCutoff.Value;
                }).ToList();

            if (peerRows.Count == 0)
                return Fail("No eligible re-process payment rows were found.");

            var now = DateTime.UtcNow;
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            foreach (var item in peerRows)
            {
                await EnsurePriorLogAsync(tenantId, item, userName, now, ct);

                item.EobStatusId = request.StatusId;
                if (request.Remarks != null)
                    item.Remark = request.Remarks;

                item.IsReProcess = true;
                AddLog(tenantId, item, request.StatusId, request.Remarks, request.RemindDate, userName, now);
            }

            anchor.IsReProcess = true;
            await _db.SaveChangesAsync(ct);

            var claimId = anchor.ClaimId;
            if (!claimId.HasValue)
            {
                claimId = await _db.BillingApptCodes.AsNoTracking()
                    .Where(x => x.TenantId == tenantId && x.ApptCodeId == anchor.ApptCodeId)
                    .Select(x => x.ClaimId)
                    .FirstOrDefaultAsync(ct);
            }

            if (claimId is > 0)
            {
                var updatedIds = peerRows.Select(x => x.Id).ToArray();
                var claim = await _db.BillingClaims
                    .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ClaimId == claimId, ct);
                var claimApptCodeIds = await _db.BillingApptCodes.AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                                && (x.ClaimId == claimId
                                    || (claim != null && claim.AppointmentId.HasValue
                                        && x.AppointmentId == claim.AppointmentId)))
                    .Select(x => x.ApptCodeId)
                    .ToListAsync(ct);
                var hasRemainingReProcess = await _db.BillingPaymentRows.AsNoTracking()
                    .AnyAsync(x => x.TenantId == tenantId
                                   && x.ApptCodeId.HasValue
                                   && claimApptCodeIds.Contains(x.ApptCodeId.Value)
                                   && x.EobStatusId == ReProcessStatusId
                                   && !updatedIds.Contains(x.Id), ct);
                if (!hasRemainingReProcess && claim != null)
                {
                    claim.EobStatusId = ReProcessCompletedStatusId;
                    await _db.SaveChangesAsync(ct);
                }
            }

            await tx.CommitAsync(ct);
            return Ok("Re-process log saved.", anchor.Id);
        });
    }

    public async Task<BillingServiceActionResultDto> AddCallProcessCodeLogAsync(
        int tenantId,
        BillingCodeWorkflowRequest request,
        string? userName,
        CancellationToken ct = default)
    {
        if (request.ApptCodeId <= 0 || request.PaymentId <= 0 || !request.StatusId.HasValue)
            return Fail("Code, payment, and status are required.");

        var row = await LoadPaymentAsync(tenantId, request.ApptCodeId, request.PaymentId, ct);
        if (row == null)
            return Fail("Payment row not found.");

        row.EobStatusId = request.StatusId;
        row.Remark = request.Remarks;
        AddLog(tenantId, row, request.StatusId, request.Remarks, request.RemindDate, userName, DateTime.UtcNow);
        await _db.SaveChangesAsync(ct);
        return Ok("Call list status updated.", row.Id);
    }

    public async Task<BillingServiceActionResultDto> AddClosedCodeLogAsync(
        int tenantId,
        BillingCodeWorkflowRequest request,
        string? userName,
        CancellationToken ct = default)
    {
        if (request.ApptCodeId <= 0 || request.PaymentId <= 0)
            return Fail("Invalid code or payment row.");

        var row = await LoadPaymentAsync(tenantId, request.ApptCodeId, request.PaymentId, ct);
        if (row == null)
            return Fail("Payment row not found.");

        if (request.StatusId == VerifyCloseStatusId)
        {
            if (!await ValidateProcessCodeAsync(request.VerificationCode, ct))
                return Fail("Code is not correct. Please try again.");

            var allowed = new[] { 1059, 1072, 1074, 1080, 1079 };
            if (row.EobStatusId is not int status || !allowed.Contains(status))
                return Fail("Can't update this status.");

            row.IsClosed = true;
            row.Remark = request.Remarks;
            row.WProcessDate = DateTime.UtcNow;
            AddLog(tenantId, row, VerifyCloseStatusId, request.Remarks, null, userName, DateTime.UtcNow);
        }
        else
        {
            if (request.StatusId.HasValue)
                row.EobStatusId = request.StatusId;
            row.Remark = request.Remarks;
            AddLog(tenantId, row, row.EobStatusId, request.Remarks, null, userName, DateTime.UtcNow);
        }

        await _db.SaveChangesAsync(ct);
        return Ok("Closed list updated.", row.Id);
    }

    public async Task<BillingServiceActionResultDto> AddClearedCodeLogAsync(
        int tenantId,
        BillingClearedWorkflowRequest request,
        string? userName,
        CancellationToken ct = default)
    {
        if (request.ApptCodeId <= 0 || request.PaymentId <= 0)
            return Fail("Invalid code or payment row.");

        if (request.StatusId == VerifyCloseStatusId
            && !await ValidateProcessCodeAsync(request.VerificationCode, ct))
            return Fail("Code is not correct. Please try again.");

        var row = await LoadPaymentAsync(tenantId, request.ApptCodeId, request.PaymentId, ct);
        if (row == null)
            return Fail("Payment row not found.");

        if (request.StatusId.HasValue)
            row.EobStatusId = request.StatusId;
        if (request.Remarks != null)
            row.Remark = request.Remarks;

        if (request.AmountPaid.HasValue)
        {
            if (request.StatusId == 1080)
                row.PatientResponsibility = request.AmountPaid;
            else
                row.PaidAmount = request.AmountPaid;
        }

        if (request.PatientResponsibilityAmount.HasValue)
            row.PatientResponsibility = request.PatientResponsibilityAmount;

        if (!string.IsNullOrWhiteSpace(request.PaidCheckNo))
            row.EobCheckNo = request.PaidCheckNo.Trim();

        row.IsReProcess = true;
        AddLog(tenantId, row, request.StatusId ?? row.EobStatusId, request.Remarks, request.RemindDate, userName, DateTime.UtcNow);
        await _db.SaveChangesAsync(ct);
        return Ok("Cleared / CPT processed row updated.", row.Id);
    }

    public async Task<BillingServiceActionResultDto> AddManualPaymentAsync(
        int tenantId,
        BillingManualPaymentRequest request,
        string? userName,
        CancellationToken ct = default)
    {
        if (request.ApptCodeId <= 0)
            return Fail("Appt code is required.");

        var code = await _db.BillingApptCodes.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ApptCodeId == request.ApptCodeId, ct);
        if (code == null)
            return Fail("Appointment code not found.");

        var loadDate = request.PaymentDate?.ToString("yyyy-MM-dd HH:mm:ss") ?? DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");
        var duplicate = await _db.BillingPaymentRows.AnyAsync(x =>
            x.TenantId == tenantId
            && x.ApptCodeId == request.ApptCodeId
            && x.LoadDate == loadDate
            && x.PaidAmount == request.PaidAmount, ct);
        if (duplicate)
            return Fail("A manual payment with the same date and amount already exists.");

        var entity = new BillingPaymentRow
        {
            TenantId = tenantId,
            ApptCodeId = request.ApptCodeId,
            ClaimId = code.ClaimId,
            OrgId = code.OrgId,
            PaidAmount = request.PaidAmount,
            PatientResponsibility = request.PatientResponsibilityAmount,
            Coinsurance = request.CoinsuranceAmount,
            Deductible = request.DeductibleAmount,
            EobStatusId = request.StatusId,
            Remark = request.Remarks,
            EobCheckNo = request.EobCheckNo,
            LoadDate = loadDate,
            CreatedDate = DateTime.UtcNow
        };
        _db.BillingPaymentRows.Add(entity);
        await _db.SaveChangesAsync(ct);
        return Ok("Manual payment saved.", entity.Id);
    }

    public async Task<BillingServiceActionResultDto> MarkClaimArAsync(
        int tenantId,
        IReadOnlyList<int> claimIds,
        bool isAr,
        CancellationToken ct = default)
    {
        if (claimIds == null || claimIds.Count == 0)
            return Fail("No claims selected.");

        var claims = await _db.BillingClaims
            .Where(x => x.TenantId == tenantId && claimIds.Contains(x.ClaimId))
            .ToListAsync(ct);
        foreach (var claim in claims)
            claim.IsAr = isAr;

        await _db.SaveChangesAsync(ct);
        return new BillingServiceActionResultDto
        {
            Success = true,
            Message = $"{claims.Count} claim(s) updated.",
            AffectedCount = claims.Count
        };
    }

    private async Task<BillingPaymentRow?> LoadPaymentAsync(int tenantId, int apptCodeId, int paymentId, CancellationToken ct) =>
        await _db.BillingPaymentRows.FirstOrDefaultAsync(x =>
            x.TenantId == tenantId && x.ApptCodeId == apptCodeId && x.Id == paymentId, ct);

    private async Task<bool> ValidateProcessCodeAsync(string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var normalized = code.Trim();
        return await _db.BillingProcessCodes.AsNoTracking()
            .AnyAsync(x => x.ProcessId == BillingProcessId && x.IsActive != false
                           && x.CodeValue == normalized, ct);
    }

    private async Task EnsurePriorLogAsync(
        int tenantId,
        BillingPaymentRow item,
        string? userName,
        DateTime now,
        CancellationToken ct)
    {
        if (item.EobStatusId != ReProcessStatusId)
            return;

        var exists = await _db.BillingClaimCodeStatusLogs.AnyAsync(x =>
            x.TenantId == tenantId && x.ApptCodeId == item.ApptCodeId && x.CodeAmtId == item.Id
            && x.StatusId == ReProcessStatusId, ct);
        if (exists)
            return;

        AddLog(tenantId, item, ReProcessStatusId, item.Remark, null, userName, now);
    }

    private void AddLog(
        int tenantId,
        BillingPaymentRow row,
        int? statusId,
        string? remarks,
        DateTime? remindDate,
        string? userName,
        DateTime created)
    {
        _db.BillingClaimCodeStatusLogs.Add(new BillingClaimCodeStatusLog
        {
            TenantId = tenantId,
            ApptCodeId = row.ApptCodeId,
            CodeAmtId = row.Id,
            StatusId = statusId,
            Remarks = remarks,
            Remind_Date = remindDate,
            CreatedBy = userName,
            CreatedDate = created
        });
    }

    private static DateTime? ParseLoadDate(string? loadDate)
    {
        if (string.IsNullOrWhiteSpace(loadDate)) return null;
        return DateTime.TryParse(loadDate, out var dt) ? dt : null;
    }

    private static BillingServiceActionResultDto Ok(string message, int? id = null) =>
        new() { Success = true, Message = message, Id = id };

    private static BillingServiceActionResultDto Fail(string message) =>
        new() { Success = false, Message = message };
}
