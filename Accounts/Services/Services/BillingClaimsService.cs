using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Billing;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class BillingClaimsService : IBillingClaimsService
{
    private readonly ApplicationDbContext _db;

    /// <summary>Legacy Patients/Create Payment → Correct (Claim/CorrectReprocessClaims) PaymentStatus filter.</summary>
    private static readonly HashSet<string> CorrectReprocessPaymentStatusNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Processed", "Adjusted", "Appeal", "Call", "Cleared", "Closed",
        "IMS Updated", "inActive", "NFA", "Non Economical", "Pending",
        "Re Process", "Re Submit", "Secondary", "Secondary (M)"
    };

    public BillingClaimsService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<BillingPaymentRowDto>> ListClaimsAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        string tab = "claims",
        int? statusId = null,
        int? carrierId = null,
        CancellationToken ct = default)
    {
        var orgId = await ResolveOrganizationIdAsync(tenantId, ct);
        return await SpListQuery.ExecAsync<BillingPaymentRowDto>(
            _db,
            "EXEC dbo.usp_Billing_Claims_List @TenantId, @OrgId, @DateFrom, @DateTo, @Tab, @StatusId, @CarrierId",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Int("@OrgId", orgId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo),
            SpListQuery.StringNullable("@Tab", tab),
            SpListQuery.IntNullable("@StatusId", statusId),
            SpListQuery.IntNullable("@CarrierId", carrierId));
    }

    public async Task<IReadOnlyList<BillingEobRowDto>> ListEobsAsync(
        int tenantId, DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct = default) =>
        await SpListQuery.ExecAsync<BillingEobRowDto>(
            _db, "EXEC dbo.usp_Billing_Eob_List @TenantId, @DateFrom, @DateTo", ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));

    public async Task<IReadOnlyList<BillingClaimCodeDetailDto>> ListClaimCodeDetailsAsync(
        int tenantId, int claimId, int? appointmentId, CancellationToken ct = default) =>
        await SpListQuery.ExecAsync<BillingClaimCodeDetailDto>(
            _db, "EXEC dbo.usp_Billing_ClaimCodeDetails_List @TenantId, @ClaimId, @AppointmentId", ct,
            SpListQuery.TenantId(tenantId), SpListQuery.Int("@ClaimId", claimId),
            SpListQuery.IntNullable("@AppointmentId", appointmentId));

    public async Task<BillingPaymentRowDto?> GetClaimByIdAsync(int tenantId, int claimId, CancellationToken ct = default)
    {
        var orgId = await ResolveOrganizationIdAsync(tenantId, ct);
        var list = await SpListQuery.ExecAsync<BillingPaymentRowDto>(
            _db,
            "EXEC dbo.usp_Billing_Claims_List @TenantId, @OrgId, @DateFrom, @DateTo, @Tab, @StatusId, @CarrierId",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Int("@OrgId", orgId),
            SpListQuery.DateNullable("@DateFrom", null),
            SpListQuery.DateNullable("@DateTo", null),
            SpListQuery.StringNullable("@Tab", "payment"),
            SpListQuery.IntNullable("@StatusId", null),
            SpListQuery.IntNullable("@CarrierId", null));

        return list.FirstOrDefault(x => x.Id == claimId);
    }

    public async Task<int> CreateClaimAsync(
        int tenantId,
        CreateBillingClaimRequest request,
        string? userId,
        CancellationToken ct = default)
    {
        if (!request.AppointmentId.HasValue)
            throw new InvalidOperationException("An appointment is required to create a claim.");
        if (request.CptCodes.Count == 0)
            throw new InvalidOperationException("At least one CPT line is required.");

        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var orgId = await ResolveOrganizationIdAsync(tenantId, ct);
        var appointment = await _db.BillingAppointments
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.OrgId == orgId && x.AppointmentId == request.AppointmentId.Value, ct)
            ?? throw new InvalidOperationException("The selected appointment does not belong to this tenant and organization.");
        if (await _db.BillingClaims.AsNoTracking().AnyAsync(x => x.TenantId == tenantId && x.AppointmentId == appointment.AppointmentId, ct))
            throw new InvalidOperationException("A claim already exists for the selected appointment.");

        var patientId = appointment.PatientId
            ?? throw new InvalidOperationException("The selected appointment is not linked to a patient.");
        var requestedProcedureIds = request.CptCodes.Where(x => x.ProcedureCodeId.HasValue)
            .Select(x => x.ProcedureCodeId!.Value).Distinct().ToArray();
        var procedureLookup = await _db.BillingProcedureCodes.AsNoTracking()
            .Where(x => requestedProcedureIds.Contains(x.ProcCodeId) && (x.TenantId == tenantId || x.TenantId == null))
            .ToDictionaryAsync(x => x.ProcCodeId, ct);
        var now = DateTime.UtcNow;
        var claim = new BillingClaim
        {
            TenantId = tenantId,
            OrgId = orgId,
            AppointmentId = appointment.AppointmentId,
            PatientId = patientId,
            CarrierId = request.CarrierId,
            PolicyNumber = request.PolicyNumber,
            TotalBilled = request.CptCodes.Sum(x => Math.Max(1, x.Unit) * (x.ClaimAmount ?? 0)),
            TotalAllowed = request.CptCodes.Sum(x => Math.Max(1, x.Unit) * (x.InsuranceRate ?? 0)),
            PatientResponsibility = request.PatientResponsibility ?? 0,
            StatusId = 19,
            // A pending claim is not submitted until the user explicitly
            // supplies a submission date or changes it to Submitted.
            SubmittedDate = request.SubmittedDate,
            Remarks = request.Remarks,
            CreatedDate = now,
            CreatedByUserId = userId
        };

        _db.BillingClaims.Add(claim);
        await _db.SaveChangesAsync(ct);

        appointment.IsClaimed = true;

        foreach (var cpt in request.CptCodes)
        {
            BillingProcedureCode? procedure = null;
            if (cpt.ProcedureCodeId.HasValue)
                procedureLookup.TryGetValue(cpt.ProcedureCodeId.Value, out procedure);
            var procedureText = (procedure?.Codes ?? cpt.ProcedureCode).Trim();
            if (procedureText.Length == 0)
                throw new InvalidOperationException("Every CPT line must have a valid procedure code.");
            var unit = Math.Max(1, cpt.Unit);
            var unitCharge = cpt.ClaimAmount ?? procedure?.StandardRate ?? 0;
            var unitInsurance = cpt.InsuranceRate ?? 0;
            var code = new BillingApptCode
            {
                TenantId = tenantId,
                ClaimId = claim.ClaimId,
                AppointmentId = appointment.AppointmentId,
                PatientId = patientId,
                OrgId = orgId,
                ProcedureCodeId = procedure?.ProcCodeId,
                ProcedureCode = procedureText,
                Unit = unit,
                TypeId = cpt.TypeId,
                ClaimAmount = unitCharge,
                TotalClaimAmount = unit * unitCharge,
                InsuranceRate = unitInsurance,
                InsuranceAmount = unit * unitInsurance,
                Modifiers = cpt.Modifiers?.Trim(),
                PolicyNumber = cpt.PolicyNumber ?? request.PolicyNumber,
                CarrierId = cpt.CarrierId ?? request.CarrierId,
                InsuranceCompanyId = cpt.InsuranceCompanyId,
                FillSource = "Manual",
                CreatedDate = now,
                CreatedByUserId = userId
            };
            _db.BillingApptCodes.Add(code);
            await _db.SaveChangesAsync(ct);
            AddGroupCodes(tenantId, orgId, claim.ClaimId, code.ApptCodeId, null, cpt.GroupCodes);
        }

        var log = new BillingClaimsLog
        {
            TenantId = tenantId,
            ClaimId = claim.ClaimId,
            StatusId = 1070,
            LogDate = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
            Remarks = "Claim created",
            CreatedDate = now
        };
        _db.BillingClaimsLogs.Add(log);
        _db.BillingPatientAppointmentLogs.Add(new BillingPatientAppointmentLog
        {
            TenantId = tenantId, ApptId = appointment.AppointmentId, ProcessDate = now,
            StatusId = 19, Remarks = "Claim created", CreatedBy = userId, CreatedDate = now
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return claim.ClaimId;
    }

    public async Task<bool> UpdateClaimAsync(
        int tenantId,
        int claimId,
        CreateBillingClaimRequest request,
        string? userId,
        CancellationToken ct = default)
    {
        var claim = await _db.BillingClaims.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ClaimId == claimId, ct);
        if (claim == null) return false;

        claim.CarrierId = request.CarrierId ?? claim.CarrierId;
        claim.PolicyNumber = request.PolicyNumber ?? claim.PolicyNumber;
        if (request.TotalBilled.HasValue) claim.TotalBilled = request.TotalBilled.Value;
        if (request.TotalAllowed.HasValue) claim.TotalAllowed = request.TotalAllowed.Value;
        if (request.PatientResponsibility.HasValue) claim.PatientResponsibility = request.PatientResponsibility.Value;
        if (request.SubmittedDate.HasValue) claim.SubmittedDate = request.SubmittedDate.Value;
        if (!string.IsNullOrWhiteSpace(request.Remarks)) claim.Remarks = request.Remarks;

        var log = new BillingClaimsLog
        {
            TenantId = tenantId,
            ClaimId = claim.ClaimId,
            StatusId = claim.StatusId,
            LogDate = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
            Remarks = "Claim updated",
            CreatedDate = DateTime.UtcNow
        };
        _db.BillingClaimsLogs.Add(log);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> UpdateClaimStatusAsync(
        int tenantId,
        int claimId,
        int statusId,
        string? remarks,
        string? userId,
        string? policyNumber = null,
        CancellationToken ct = default)
    {
        var claim = await _db.BillingClaims.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ClaimId == claimId, ct);
        if (claim == null) return false;

        claim.StatusId = statusId;
        if (claim.SubmittedDate == null && statusId is 1049 or 20 or 1059)
        {
            claim.SubmittedDate = DateTime.UtcNow;
        }
        if (!string.IsNullOrWhiteSpace(remarks))
        {
            claim.Remarks = remarks;
        }
        if (!string.IsNullOrWhiteSpace(policyNumber))
        {
            claim.PolicyNumber = policyNumber.Trim();
        }

        var log = new BillingClaimsLog
        {
            TenantId = tenantId,
            ClaimId = claim.ClaimId,
            StatusId = statusId,
            LogDate = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
            Remarks = string.IsNullOrWhiteSpace(remarks) ? $"Status changed to {statusId}" : remarks,
            CreatedDate = DateTime.UtcNow
        };
        _db.BillingClaimsLogs.Add(log);
        if (claim.AppointmentId.HasValue)
            _db.BillingPatientAppointmentLogs.Add(new BillingPatientAppointmentLog
            {
                TenantId = tenantId, ApptId = claim.AppointmentId, ProcessDate = DateTime.UtcNow,
                StatusId = statusId, Remarks = remarks, CreatedBy = userId, CreatedDate = DateTime.UtcNow
            });

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> PostClaimPaymentAsync(
        int tenantId,
        int claimId,
        PostClaimPaymentRequest request,
        string? userId,
        CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var claim = await _db.BillingClaims.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ClaimId == claimId, ct);
        if (claim == null) return false;

        var orgId = await ResolveOrganizationIdAsync(tenantId, ct);
        var apptCodeId = request.ApptCodeId ?? await _db.BillingApptCodes
            .Where(x => x.TenantId == tenantId && x.ClaimId == claimId)
            .OrderBy(x => x.ApptCodeId).Select(x => (int?)x.ApptCodeId).FirstOrDefaultAsync(ct);
        if (!apptCodeId.HasValue) return false;

        var code = await _db.BillingApptCodes.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.ClaimId == claimId && x.ApptCodeId == apptCodeId.Value, ct);
        if (code == null) return false;
        var normalizedCheck = request.EobCheckNo?.Trim();
        var paymentRow = !string.IsNullOrWhiteSpace(normalizedCheck)
            ? await _db.BillingPaymentRows.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ApptCodeId == apptCodeId && x.EobCheckNo == normalizedCheck && x.IsClosed != true, ct)
            : null;
        var eobStatusId = request.PaidAmount > 0 ? 1059 : 1050;
        if (!string.IsNullOrWhiteSpace(request.EobCheckNo))
        {
            claim.EobCheckNo = request.EobCheckNo.Trim();
        }

        paymentRow ??= new BillingPaymentRow
        {
            TenantId = tenantId,
            ApptCodeId = apptCodeId,
            ClaimId = claimId,
            OrgId = orgId,
            CreatedDate = DateTime.UtcNow
        };
        paymentRow.EobCheckNo = normalizedCheck;
        paymentRow.PaidAmount = request.PaidAmount;
        paymentRow.PatientResponsibility = request.PatientResponsibility;
        paymentRow.Coinsurance = request.Coinsurance;
        paymentRow.Deductible = request.Deductible;
        paymentRow.AllowedAmount = request.AllowedAmount;
        paymentRow.LoadDate = (request.LoadDate ?? DateTime.UtcNow).ToString("O");
        paymentRow.EobStatusId = eobStatusId;
        paymentRow.Remark = request.Remarks;
        paymentRow.IsClosed = request.IsClosed;
        paymentRow.IsReProcess = request.IsReProcess;
        if (paymentRow.Id == 0) _db.BillingPaymentRows.Add(paymentRow);
        await _db.SaveChangesAsync(ct);
        var oldGroups = await _db.BillingClaimGroupCodes
            .Where(x => x.TenantId == tenantId && x.CodeAmtId == paymentRow.Id).ToListAsync(ct);
        _db.BillingClaimGroupCodes.RemoveRange(oldGroups);
        AddGroupCodes(tenantId, orgId, claimId, apptCodeId.Value, paymentRow.Id, request.GroupCodes);

        code.Paid = request.PaidAmount;
        code.PatientResponsibility = request.PatientResponsibility;
        code.CoInsurance = request.Coinsurance;
        code.Deductible = request.Deductible;
        code.EobAllowed = request.AllowedAmount;
        code.LineEobStatusId = eobStatusId;
        code.Balance = (code.InsuranceAmount ?? 0) - request.PaidAmount - (request.PatientResponsibility ?? 0);
        claim.EobStatusId = eobStatusId;
        if (!string.IsNullOrWhiteSpace(normalizedCheck)) claim.EobCheckNo = normalizedCheck;

        var log = new BillingClaimsLog
        {
            TenantId = tenantId,
            ClaimId = claimId,
            StatusId = eobStatusId,
            LogDate = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
            Remarks = $"Payment posted: {request.PaidAmount} (Check: {request.EobCheckNo})",
            CreatedDate = DateTime.UtcNow
        };
        _db.BillingClaimsLogs.Add(log);

        await _db.SaveChangesAsync(ct);
        claim.TotalPaid = await _db.BillingPaymentRows.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ClaimId == claimId && x.IsClosed != true)
            .SumAsync(x => x.PaidAmount ?? 0, ct);
        claim.PatientResponsibility = await _db.BillingApptCodes.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ClaimId == claimId)
            .SumAsync(x => x.PatientResponsibility ?? 0, ct);
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task<int> ResolveOrganizationIdAsync(int tenantId, CancellationToken ct) =>
        await _db.Tenants.AsNoTracking().Where(x => x.Id == tenantId)
            .Select(x => x.OrganizationTreeId).SingleAsync(ct);

    private void AddGroupCodes(int tenantId, int orgId, int claimId, int apptCodeId, int? paymentId,
        IEnumerable<CreateBillingGroupCodeRequest> rows)
    {
        foreach (var row in rows.Where(x => !string.IsNullOrWhiteSpace(x.GroupCode)))
        {
            _db.BillingClaimGroupCodes.Add(new BillingClaimGroupCode
            {
                TenantId = tenantId, OrgId = orgId, AppClaimId = claimId, AppCodeId = apptCodeId,
                CodeAmtId = paymentId, GroupCode = NormalizeGroupCode(row.GroupCode),
                GroupAmount = row.GroupAmount, CreatedDate = DateTime.UtcNow
            });
        }
    }

    private static string NormalizeGroupCode(string value)
    {
        var code = value.Trim().ToUpperInvariant().Replace(" ", string.Empty);
        if (!code.Contains('-') && code.Length > 2) code = $"{code[..2]}-{code[2..]}";
        return code;
    }

    public async Task<BillingClaimLookupsDto> GetClaimLookupsAsync(int tenantId, CancellationToken ct = default)
    {
        var carriers = await _db.BillingCarriers.AsNoTracking()
            .Where(x => x.TenantId == tenantId || x.TenantId == null)
            .OrderBy(x => x.CarrierName)
            .Select(x => new { x.CarrierId, x.CarrierName })
            .ToListAsync(ct);

        var codes = await _db.BillingProcedureCodes.AsNoTracking()
            .Where(x => x.TenantId == tenantId || x.TenantId == null)
            .OrderBy(x => x.Codes)
            .Select(x => new { x.ProcCodeId, x.Codes, x.Description, x.StandardRate })
            .ToListAsync(ct);

        var statuses = await RoznamchaStatusCatalog.Query(_db, "Billing")
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.ColorCode })
            .ToListAsync(ct);

        var offices = await _db.BillingOffices.AsNoTracking()
            .OrderBy(x => x.OfficeName)
            .Select(x => new { x.OfficeId, x.OfficeName })
            .ToListAsync(ct);

        var ptTypes = await _db.BillingPatientTypes.AsNoTracking()
            .OrderBy(x => x.PtType)
            .Select(x => new { x.PtTypeId, x.PtType })
            .ToListAsync(ct);

        return new BillingClaimLookupsDto
        {
            Carriers = carriers.Cast<object>().ToList(),
            ProcedureCodes = codes.Cast<object>().ToList(),
            Statuses = statuses.Cast<object>().ToList(),
            Offices = offices.Cast<object>().ToList(),
            PatientTypes = ptTypes.Cast<object>().ToList()
        };
    }

    public async Task<IReadOnlyList<BillingClaimLogRowDto>> GetClaimLogsAsync(int tenantId, int claimId, CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingClaimLogRowDto>(
            _db,
            "EXEC dbo.usp_Billing_ClaimLogs_List @TenantId, @ClaimId",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Int("ClaimId", claimId));
    }

    public async Task<IReadOnlyList<BillingClaimDocumentRowDto>> GetClaimDocumentsAsync(int tenantId, int claimId, CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingClaimDocumentRowDto>(
            _db,
            "EXEC dbo.usp_Billing_ClaimDocuments_List @TenantId, @ClaimId",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Int("ClaimId", claimId));
    }

    public async Task<BillingBatchActionResultDto> CorrectReprocessClaimsAsync(
        int tenantId, DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct = default)
    {
        try
        {
            var rollupCtx = await BillingEobStatusNeglectRollup.LoadAsync(_db, ct);
            var paymentStatusNames = await _db.Database
                .SqlQueryRaw<LegacyProcessStatusRow>(
                    """
                    SELECT StatusId, StatusName
                    FROM dbo.vgetProcessStatus WITH (NOLOCK)
                    WHERE ProcessId = 20 AND StatusId IS NOT NULL
                    """)
                .ToDictionaryAsync(x => x.StatusId, x => x.StatusName, ct);

            var claimQuery = _db.BillingClaims.AsNoTracking().Where(x => x.TenantId == tenantId);
            if (dateFrom.HasValue || dateTo.HasValue)
            {
                var df = dateFrom?.ToDateTime(TimeOnly.MinValue);
                var dtLimit = dateTo?.ToDateTime(TimeOnly.MaxValue);
                claimQuery = claimQuery.Where(x => _db.BillingAppointments.Any(a =>
                    a.AppointmentId == x.AppointmentId && a.TenantId == tenantId &&
                    (!df.HasValue || a.DOS >= df.Value) &&
                    (!dtLimit.HasValue || a.DOS <= dtLimit.Value)));
            }

            var claimsInRange = await claimQuery
                .Select(x => new { x.ClaimId, x.AppointmentId, x.EobStatusId })
                .ToListAsync(ct);

            var processedList = claimsInRange.Where(item =>
            {
                if (!item.EobStatusId.HasValue) return false;
                if (!paymentStatusNames.TryGetValue(item.EobStatusId.Value, out var paymentStatus)) return false;
                return !string.IsNullOrWhiteSpace(paymentStatus)
                       && CorrectReprocessPaymentStatusNames.Contains(paymentStatus.Trim());
            }).ToList();

            if (processedList.Count == 0)
            {
                return new BillingBatchActionResultDto
                {
                    Success = true,
                    AffectedCount = 0,
                    Message = "No processed records found."
                };
            }

            var appointmentIds = processedList
                .Where(x => x.AppointmentId.HasValue)
                .Select(x => x.AppointmentId!.Value)
                .Distinct()
                .ToList();

            var apptCodes = await _db.BillingApptCodes.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.AppointmentId.HasValue && appointmentIds.Contains(x.AppointmentId.Value))
                .Select(x => new { x.ApptCodeId, x.AppointmentId })
                .ToListAsync(ct);

            var codesByAppointment = apptCodes
                .GroupBy(x => x.AppointmentId!.Value)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ApptCodeId).ToList());

            var apptCodeIds = apptCodes.Select(x => x.ApptCodeId).ToList();
            var amountRows = await _db.BillingPaymentRows
                .Where(x => x.TenantId == tenantId && x.ApptCodeId.HasValue && apptCodeIds.Contains(x.ApptCodeId.Value))
                .Select(x => new { ApptCodeId = x.ApptCodeId!.Value, x.EobStatusId })
                .ToListAsync(ct);

            var amountsByApptCode = amountRows
                .Where(x => x.EobStatusId.HasValue)
                .GroupBy(x => x.ApptCodeId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.EobStatusId!.Value).ToList());

            var claimIdsToUpdate = processedList.Select(x => x.ClaimId).Distinct().ToList();
            var claimEntities = await _db.BillingClaims
                .Where(x => x.TenantId == tenantId && claimIdsToUpdate.Contains(x.ClaimId))
                .ToDictionaryAsync(x => x.ClaimId, ct);

            var updatedCount = 0;
            var skippedCount = 0;

            foreach (var item in processedList)
            {
                if (!item.AppointmentId.HasValue
                    || !codesByAppointment.TryGetValue(item.AppointmentId.Value, out var codeIds)
                    || codeIds.Count == 0)
                {
                    skippedCount++;
                    continue;
                }

                var eodStatuses = new List<int>();
                foreach (var codeId in codeIds)
                {
                    if (amountsByApptCode.TryGetValue(codeId, out var statuses))
                        eodStatuses.AddRange(statuses);
                }

                if (eodStatuses.Count == 0)
                {
                    skippedCount++;
                    continue;
                }

                if (!claimEntities.TryGetValue(item.ClaimId, out var claimInfo))
                {
                    skippedCount++;
                    continue;
                }

                if (!BillingEobStatusNeglectRollup.TryResolveClaimEobStatus(eodStatuses, rollupCtx, out var targetStatusId))
                {
                    skippedCount++;
                    continue;
                }

                claimInfo.EobStatusId = targetStatusId;
                updatedCount++;
            }

            if (updatedCount > 0)
                await _db.SaveChangesAsync(ct);

            return new BillingBatchActionResultDto
            {
                Success = true,
                AffectedCount = updatedCount,
                Message = $"Total processed records: {processedList.Count}, Updated: {updatedCount}, Skipped: {skippedCount}"
            };
        }
        catch (Exception ex)
        {
            return new BillingBatchActionResultDto
            {
                Success = false,
                AffectedCount = 0,
                Message = $"Error: {ex.Message}"
            };
        }
    }

    public async Task<BillingBatchActionResultDto> SettledClaimsPaymentAsync(
        int tenantId, DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct = default)
    {
        try
        {
            var gridRows = await ListClaimsAsync(tenantId, dateFrom, dateTo, "payment", null, null, ct);
            var data = gridRows
                .Where(x => !string.IsNullOrWhiteSpace(x.EobCheckNumber))
                .ToList();

            if (data.Count == 0)
            {
                return new BillingBatchActionResultDto { Success = true, AffectedCount = 0, Message = string.Empty };
            }

            var settledRozKeys = await _db.RoznamchaEntries.AsNoTracking()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.EnterStatusId == 20 && r.IsSettled)
                .Select(r => new { r.EobCheckNo, r.InstrumentNo })
                .ToListAsync(ct);

            var settledChecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in settledRozKeys)
            {
                if (!string.IsNullOrWhiteSpace(row.EobCheckNo))
                    settledChecks.Add(row.EobCheckNo.Trim());
                if (!string.IsNullOrWhiteSpace(row.InstrumentNo))
                    settledChecks.Add(row.InstrumentNo.Trim());
            }

            static bool IsSettledCheck(HashSet<string> keys, string? checkNo)
            {
                if (string.IsNullOrWhiteSpace(checkNo)) return false;
                return keys.Contains(checkNo.Trim());
            }

            var appointmentIds = data
                .Select(x => int.TryParse(x.AppointmentId, out var apptId) ? apptId : (int?)null)
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .Distinct()
                .ToList();

            var apptCodes = await _db.BillingApptCodes
                .Where(x => x.TenantId == tenantId && x.AppointmentId.HasValue && appointmentIds.Contains(x.AppointmentId.Value))
                .ToListAsync(ct);

            var apptCodeIds = apptCodes.Select(x => x.ApptCodeId).ToList();
            var amountDetails = await _db.BillingPaymentRows
                .Where(x => x.TenantId == tenantId && x.ApptCodeId.HasValue && apptCodeIds.Contains(x.ApptCodeId.Value))
                .ToListAsync(ct);

            var amountsByApptCode = amountDetails
                .GroupBy(x => x.ApptCodeId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            var lineUpdates = 0;
            foreach (var code in apptCodes)
            {
                if (!amountsByApptCode.TryGetValue(code.ApptCodeId, out var rows))
                    continue;

                foreach (var amount in rows)
                {
                    if (amount.EobStatusId == 20)
                        continue;
                    if (amount.EobStatusId == 1080)
                        continue;
                    if (string.IsNullOrWhiteSpace(amount.EobCheckNo) || (amount.PaidAmount ?? 0) <= 0)
                        continue;
                    if (!IsSettledCheck(settledChecks, amount.EobCheckNo))
                        continue;

                    amount.EobStatusId = 20;
                    lineUpdates++;
                }
            }

            var claimIds = data.Select(x => x.Id).Distinct().ToList();
            var claims = await _db.BillingClaims
                .Where(x => x.TenantId == tenantId && claimIds.Contains(x.ClaimId))
                .ToListAsync(ct);

            var claimUpdates = 0;
            foreach (var claimData in claims)
            {
                if (!IsSettledCheck(settledChecks, claimData.EobCheckNo))
                    continue;
                claimData.EobStatusId = 20;
                claimUpdates++;
            }

            if (lineUpdates > 0 || claimUpdates > 0)
                await _db.SaveChangesAsync(ct);

            return new BillingBatchActionResultDto
            {
                Success = true,
                AffectedCount = lineUpdates + claimUpdates,
                Message = "Succesfully..........!"
            };
        }
        catch (Exception ex)
        {
            return new BillingBatchActionResultDto
            {
                Success = false,
                AffectedCount = 0,
                Message = $"Error: {ex.Message}"
            };
        }
    }

    public async Task<IReadOnlyList<BillingDuplicateClaimRowDto>> ListDuplicateClaimsAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        var list = await ListClaimsAsync(tenantId, dateFrom, dateTo, "payment", null, null, ct);
        var candidates = list
            .Where(x => !string.IsNullOrWhiteSpace(x.PatientNumber)
                        && !string.IsNullOrWhiteSpace(x.DateOfService)
                        && !string.IsNullOrWhiteSpace(x.CptIcd))
            .ToList();

        static DateTime? ParseDos(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return DateTime.TryParse(value, out var dt) ? dt.Date : null;
        }

        var groupNo = 0;
        var duplicateRows = new List<BillingDuplicateClaimRowDto>();

        foreach (var group in candidates
                     .Select(x => new { Row = x, Dos = ParseDos(x.DateOfService) })
                     .Where(x => x.Dos.HasValue)
                     .GroupBy(x => new
                     {
                         PatientNo = x.Row.PatientNumber!.Trim(),
                         Dos = x.Dos!.Value,
                         Cpt = x.Row.CptIcd!.Trim()
                     })
                     .Where(g => g.Count() > 1)
                     .OrderBy(g => g.Key.PatientNo)
                     .ThenBy(g => g.Key.Dos)
                     .ThenBy(g => g.Key.Cpt))
        {
            groupNo++;
            var ordered = group.Select(x => x.Row).OrderBy(x => x.Id).ToList();
            for (var index = 0; index < ordered.Count; index++)
            {
                var x = ordered[index];
                duplicateRows.Add(new BillingDuplicateClaimRowDto
                {
                    Id = x.Id,
                    PatientNumber = x.PatientNumber,
                    PatientName = x.PatientName,
                    PatientType = x.PatientType,
                    DateOfService = x.DateOfService,
                    Office = x.Office,
                    PolicyNumber = x.PolicyNumber,
                    CptIcd = x.CptIcd,
                    GroupCodes = x.GroupCodes,
                    ClaimAmount = x.ClaimAmount,
                    InsuranceAmount = x.InsuranceAmount,
                    PaidAmount = x.PaidAmount,
                    Status = x.Status,
                    EobStatus = x.EobStatus,
                    EobCheckNumber = x.EobCheckNumber,
                    DuplicateGroupNo = groupNo,
                    DuplicateCount = ordered.Count,
                    DuplicateRowType = index == 0 ? "Main Entry" : "Duplicate Entry"
                });
            }
        }

        return duplicateRows
            .OrderBy(x => x.DuplicateGroupNo)
            .ThenBy(x => x.DuplicateRowType == "Main Entry" ? 0 : 1)
            .ThenBy(x => x.Id)
            .ToList();
    }

    public async Task<BillingBatchActionResultDto> BatchUpdateStatusAsync(
        int tenantId, IReadOnlyList<int> claimIds, int statusId, string? remarks, string? userId, DateTime? paymentDate = null, CancellationToken ct = default)
    {
        if (claimIds == null || claimIds.Count == 0)
            return new BillingBatchActionResultDto { Success = false, AffectedCount = 0, Message = "No claims provided." };

        var claims = await _db.BillingClaims
            .Where(x => x.TenantId == tenantId && claimIds.Contains(x.ClaimId))
            .ToListAsync(ct);

        if (claims.Count == 0)
            return new BillingBatchActionResultDto { Success = false, AffectedCount = 0, Message = "No matching claims found." };

        var now = DateTime.UtcNow;
        var logDateStr = now.ToString("yyyy-MM-dd HH:mm");

        foreach (var claim in claims)
        {
            claim.StatusId = statusId;
            if (statusId is 1049 or 20 or 1059)
            {
                claim.SubmittedDate ??= paymentDate ?? now;
            }
            if (!string.IsNullOrWhiteSpace(remarks))
            {
                claim.Remarks = remarks;
            }

            _db.BillingClaimsLogs.Add(new BillingClaimsLog
            {
                TenantId = tenantId,
                ClaimId = claim.ClaimId,
                StatusId = statusId,
                LogDate = logDateStr,
                Remarks = string.IsNullOrWhiteSpace(remarks) ? $"Status changed to {statusId}" : remarks,
                CreatedDate = now
            });
        }

        await _db.SaveChangesAsync(ct);

        return new BillingBatchActionResultDto
        {
            Success = true,
            AffectedCount = claims.Count,
            Message = $"Status updated to {statusId} for {claims.Count} claim(s)."
        };
    }

    public async Task<BillingBatchActionResultDto> BatchReprocessClaimsAsync(
        int tenantId, IReadOnlyList<int> claimIds, bool isReProcess, string? userId, CancellationToken ct = default)
    {
        if (claimIds == null || claimIds.Count == 0)
            return new BillingBatchActionResultDto { Success = false, AffectedCount = 0, Message = "No claims provided." };

        var claims = await _db.BillingClaims
            .Where(x => x.TenantId == tenantId && claimIds.Contains(x.ClaimId))
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var logDateStr = now.ToString("yyyy-MM-dd HH:mm");

        foreach (var claim in claims)
        {
            claim.IsRep = isReProcess;
            _db.BillingClaimsLogs.Add(new BillingClaimsLog
            {
                TenantId = tenantId,
                ClaimId = claim.ClaimId,
                StatusId = claim.StatusId,
                LogDate = logDateStr,
                Remarks = isReProcess ? "Marked for Reprocess" : "Unmarked from Reprocess",
                CreatedDate = now
            });
        }

        var idList = string.Join(",", claimIds);
        await _db.Database.ExecuteSqlRawAsync(
            $"UPDATE dbo.tblClaimCodeAmountDetails SET IsReProcess = {(isReProcess ? 1 : 0)} WHERE TenantId = {tenantId} AND ClaimId IN ({idList});",
            ct);

        await _db.SaveChangesAsync(ct);

        return new BillingBatchActionResultDto
        {
            Success = true,
            AffectedCount = claims.Count,
            Message = $"Updated reprocess state for {claims.Count} claim(s)."
        };
    }

    public async Task<BillingBatchActionResultDto> BatchArClaimsAsync(
        int tenantId, IReadOnlyList<int> claimIds, bool isAr, string? userId, CancellationToken ct = default)
    {
        if (claimIds == null || claimIds.Count == 0)
            return new BillingBatchActionResultDto { Success = false, AffectedCount = 0, Message = "No claims provided." };

        var claims = await _db.BillingClaims
            .Where(x => x.TenantId == tenantId && claimIds.Contains(x.ClaimId))
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var logDateStr = now.ToString("yyyy-MM-dd HH:mm");

        foreach (var claim in claims)
        {
            claim.IsAr = isAr;
            _db.BillingClaimsLogs.Add(new BillingClaimsLog
            {
                TenantId = tenantId,
                ClaimId = claim.ClaimId,
                StatusId = claim.StatusId,
                LogDate = logDateStr,
                Remarks = isAr ? "Moved to AR" : "Removed from AR",
                CreatedDate = now
            });
        }

        await _db.SaveChangesAsync(ct);

        return new BillingBatchActionResultDto
        {
            Success = true,
            AffectedCount = claims.Count,
            Message = $"Updated AR state for {claims.Count} claim(s)."
        };
    }

    private sealed class LegacyProcessStatusRow
    {
        public int StatusId { get; set; }
        public string StatusName { get; set; } = string.Empty;
    }
}

