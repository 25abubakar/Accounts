using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class BillingServicesService : IBillingServicesService
{
    private readonly ApplicationDbContext _db;

    public BillingServicesService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<BillingReProcessRowDto>> ListReProcessAsync(
        int tenantId,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingReProcessRowDto>(
            _db,
            "EXEC dbo.usp_Billing_ReProcess_List @TenantId, @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    public async Task<IReadOnlyList<BillingReProcessApptAmountApiRow>> ListReProcessApptAmountDetailsAsync(
        int tenantId,
        int apptId,
        CancellationToken ct = default)
    {
        if (apptId <= 0)
            return Array.Empty<BillingReProcessApptAmountApiRow>();

        var rows = await SpListQuery.ExecAsync<BillingReProcessApptAmountDetailDto>(
            _db,
            "EXEC dbo.usp_Billing_ReProcess_ApptAmountDetails_List @TenantId, @ApptId",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Int("@ApptId", apptId));

        var filtered = await ApplyReProcessApptAmountFiltersAsync(tenantId, rows, ct);
        return filtered.Select(MapReProcessApptAmountApiRow).ToList();
    }

    private static BillingReProcessApptAmountApiRow MapReProcessApptAmountApiRow(BillingReProcessApptAmountDetailDto r) =>
        new()
        {
            detailId = r.DetailId,
            id = r.Id,
            apptId = r.ApptId,
            codes = r.Codes ?? "",
            modifiers = r.Modifiers ?? "",
            insType = r.InsType ?? "",
            carrierName = r.CarrierName ?? "",
            insName = r.InsName ?? "",
            policyNumber = r.PolicyNumber ?? "",
            unit = r.Unit is > 0 ? r.Unit : 1,
            t_ClaimAmount = r.T_ClaimAmount,
            tIn_Rate = r.TIn_Rate,
            tIns_Amount = r.TIns_Amount,
            claimPaid_Amt = r.ClaimPaid_Amt,
            claimPt_R = r.ClaimPt_R,
            coins = r.Coins,
            deduction = r.Deduction,
            totBalance_amt = r.TotBalance_amt,
            totGrpAmt = r.TotGrpAmt,
            calcCodeBalance = r.CalcCodeBalance,
            grp_Codes = r.Grp_Codes ?? "",
            eob_Status = r.Eob_Status ?? "",
            eob_StatusColorCode = r.Eob_StatusColorCode,
            eob_StatusFontColor = r.Eob_StatusFontColor,
            fillSource = r.FillSource ?? "",
            remarks = r.Remarks ?? "",
            load_Date = r.Load_Date,
            attachment = r.Attachment ?? "",
        };

    private async Task<IReadOnlyList<BillingReProcessApptAmountDetailDto>> ApplyReProcessApptAmountFiltersAsync(
        int tenantId,
        IReadOnlyList<BillingReProcessApptAmountDetailDto> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return rows;

        var detailIds = rows
            .Where(x => x.DetailId.HasValue)
            .Select(x => x.DetailId!.Value)
            .Distinct()
            .ToList();

        if (detailIds.Count > 0)
        {
            var closedIds = await _db.BillingPaymentRows.AsNoTracking()
                .Where(x => x.TenantId == tenantId && detailIds.Contains(x.Id) && x.IsClosed == true)
                .Select(x => x.Id)
                .ToListAsync(ct);

            if (closedIds.Count > 0)
            {
                rows = rows
                    .Where(x => !x.DetailId.HasValue || !closedIds.Contains(x.DetailId.Value))
                    .ToList();
            }
        }

        var canonicalHealthNet = rows
            .Where(x => x.DetailId.HasValue
                        && !string.IsNullOrWhiteSpace(x.ECheckNo)
                        && string.Equals(x.FillSource, "HEALTH NET Docs", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => (x.Id, ECheckNo: x.ECheckNo!.Trim()))
            .ToDictionary(g => g.Key, g => g.Min(r => r.DetailId!.Value));

        return rows.Where(x =>
        {
            if (!x.DetailId.HasValue
                || string.IsNullOrWhiteSpace(x.ECheckNo)
                || !string.Equals(x.FillSource ?? "", "HEALTH NET Docs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var key = (x.Id, x.ECheckNo!.Trim());
            return !canonicalHealthNet.TryGetValue(key, out var keepId) || x.DetailId.Value == keepId;
        }).ToList();
    }

    public async Task<IReadOnlyList<BillingCptsProcessedRowDto>> ListCptsProcessedAsync(
        int tenantId,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingCptsProcessedRowDto>(
            _db,
            "EXEC dbo.usp_Billing_CptsProcessed_List @TenantId = @TenantId, @DateTo = @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    public async Task<IReadOnlyList<BillingArReportRowDto>> ListArReportAsync(
        int tenantId,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingArReportRowDto>(
            _db,
            "EXEC dbo.usp_Billing_ArReport_List @TenantId = @TenantId, @DateTo = @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    public async Task<IReadOnlyList<BillingStatusRuleDto>> ListStatusRulesAsync(
        CancellationToken ct = default)
    {
        const string sql = @"
            SELECT
                r.Id,
                r.RuleGroup AS RuleKey,
                r.StatusId,
                COALESCE(st.StatusName, '') AS StatusName,
                r.MixedDefaultStatusId,
                COALESCE(md.StatusName, '') AS MixedDefaultStatusName,
                r.SortOrder,
                r.IsActive
            FROM dbo.tblEobStatusNeglectRule r WITH (NOLOCK)
            LEFT JOIN dbo.tblStatus st WITH (NOLOCK) ON st.Id = r.StatusId
            LEFT JOIN dbo.tblStatus md WITH (NOLOCK) ON md.Id = r.MixedDefaultStatusId
            ORDER BY r.RuleGroup, r.SortOrder, r.StatusId;";

        return await _db.Database.SqlQueryRaw<BillingStatusRuleDto>(sql).ToListAsync(ct);
    }

    public async Task<BillingStatusRuleDto?> GetStatusRuleByIdAsync(
        int id,
        CancellationToken ct = default)
    {
        const string sql = @"
            SELECT 
                r.Id,
                r.RuleGroup AS RuleKey,
                r.StatusId,
                COALESCE(st.StatusName, '') AS StatusName,
                r.MixedDefaultStatusId,
                COALESCE(md.StatusName, '') AS MixedDefaultStatusName,
                r.SortOrder,
                r.IsActive
            FROM dbo.tblEobStatusNeglectRule r WITH (NOLOCK)
            LEFT JOIN dbo.tblStatus st WITH (NOLOCK) ON st.Id = r.StatusId
            LEFT JOIN dbo.tblStatus md WITH (NOLOCK) ON md.Id = r.MixedDefaultStatusId
            WHERE r.Id = {0};";

        return await _db.Database.SqlQueryRaw<BillingStatusRuleDto>(sql, id).FirstOrDefaultAsync(ct);
    }

    public async Task<BillingServiceActionResultDto> SaveStatusRuleAsync(
        BillingStatusRuleSaveRequestDto request,
        string? userName,
        CancellationToken ct = default)
    {
        if (request == null)
        {
            return new BillingServiceActionResultDto { Success = false, Message = "Invalid request." };
        }

        if (request.StatusId <= 0)
        {
            return new BillingServiceActionResultDto { Success = false, Message = "Please select valid status." };
        }

        var normalizedRuleKey = string.IsNullOrWhiteSpace(request.RuleKey) ? null : request.RuleKey.Trim();

        bool alreadyExists = await _db.BillingEobStatusRules
            .AnyAsync(x => x.Id != request.Id
                        && x.RuleGroup == normalizedRuleKey
                        && x.StatusId == request.StatusId
                        && x.IsActive, ct);

        if (alreadyExists)
        {
            return new BillingServiceActionResultDto
            {
                Success = false,
                Message = "This status already exists for this rule key."
            };
        }

        if (request.Id > 0)
        {
            if (string.IsNullOrWhiteSpace(request.RuleKey))
            {
                return new BillingServiceActionResultDto { Success = false, Message = "Rule key is required." };
            }

            var entity = await _db.BillingEobStatusRules
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);

            if (entity == null)
            {
                return new BillingServiceActionResultDto { Success = false, Message = "Rule not found." };
            }

            entity.RuleGroup = normalizedRuleKey;
            entity.StatusId = request.StatusId;
            entity.MixedDefaultStatusId = request.MixedDefaultStatusId;
            entity.SortOrder = request.SortOrder;
            entity.IsActive = request.IsActive.GetValueOrDefault(true);
            entity.UpdatedBy = userName;
            entity.UpdatedDate = DateTime.UtcNow;

            await _db.SaveChangesAsync(ct);
            return new BillingServiceActionResultDto
            {
                Success = true,
                Message = "Rule updated successfully.",
                Id = entity.Id
            };
        }
        else
        {
            var entity = new BillingEobStatusRule
            {
                RuleGroup = normalizedRuleKey,
                StatusId = request.StatusId,
                MixedDefaultStatusId = request.MixedDefaultStatusId,
                SortOrder = request.SortOrder,
                IsActive = request.IsActive.GetValueOrDefault(true),
                CreatedBy = userName,
                CreatedDate = DateTime.UtcNow
            };

            _db.BillingEobStatusRules.Add(entity);
            await _db.SaveChangesAsync(ct);

            return new BillingServiceActionResultDto
            {
                Success = true,
                Message = "Rule created successfully.",
                Id = entity.Id
            };
        }
    }

    public async Task<BillingServiceActionResultDto> DeleteStatusRuleAsync(
        int id,
        string? userName,
        CancellationToken ct = default)
    {
        var entity = await _db.BillingEobStatusRules
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (entity == null)
        {
            return new BillingServiceActionResultDto { Success = false, Message = "Rule not found." };
        }

        entity.IsActive = false;
        entity.UpdatedBy = userName;
        entity.UpdatedDate = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        return new BillingServiceActionResultDto
        {
            Success = true,
            Message = "Rule removed successfully.",
            Id = entity.Id
        };
    }

    public async Task<IReadOnlyList<BillingStatusOptionDto>> ListStatusOptionsAsync(
        CancellationToken ct = default)
    {
        // Legacy EobStatusNeglectRule dropdown: vgetProcessStatus ProcessId = 20.
        const string sql = @"
            SELECT
                v.StatusId AS Id,
                MAX(COALESCE(v.StatusName, N'')) AS Text,
                MAX(v.ColorCode) AS ColorCode,
                MAX(v.FontColor) AS FontColor
            FROM dbo.vgetProcessStatus v WITH (NOLOCK)
            WHERE v.ProcessId = 20 AND v.StatusId IS NOT NULL
            GROUP BY v.StatusId
            ORDER BY MAX(v.StatusName) ASC;";

        return await _db.Database.SqlQueryRaw<BillingStatusOptionDto>(sql).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<BillingStatusOptionDto>> ListWorkflowStatusOptionsAsync(
        string workflowKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(workflowKey))
            return Array.Empty<BillingStatusOptionDto>();

        const string sql = @"
            SELECT
                optionRow.StatusId AS Id,
                MAX(COALESCE(statusRow.StatusName, N'')) AS Text,
                MAX(statusRow.ColorCode) AS ColorCode,
                MAX(statusRow.FontColor) AS FontColor
            FROM dbo.tblBillingWorkflowStatusOption optionRow WITH (NOLOCK)
            INNER JOIN dbo.vgetProcessStatus statusRow WITH (NOLOCK)
                ON statusRow.ProcessId = 20
               AND statusRow.StatusId = optionRow.StatusId
            WHERE optionRow.WorkflowKey = {0}
              AND optionRow.IsActive = 1
            GROUP BY optionRow.StatusId, optionRow.DisplayOrder
            ORDER BY optionRow.DisplayOrder, optionRow.StatusId;";

        return await _db.Database
            .SqlQueryRaw<BillingStatusOptionDto>(sql, workflowKey.Trim().ToUpperInvariant())
            .ToListAsync(ct);
    }

    // ── Child 4: Call List ──────────────────────────────────────────────────────
    public async Task<IReadOnlyList<BillingCallListRowDto>> ListCallListAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingCallListRowDto>(
            _db,
            "EXEC dbo.usp_Billing_CallList_List @TenantId = @TenantId, @DateFrom = @DateFrom, @DateTo = @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    // ── Child 5: Closed List ────────────────────────────────────────────────────
    public async Task<IReadOnlyList<BillingClosedListRowDto>> ListClosedListAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingClosedListRowDto>(
            _db,
            "EXEC dbo.usp_Billing_ClosedList_List @TenantId = @TenantId, @DateFrom = @DateFrom, @DateTo = @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    // ── Child 6: Master List ────────────────────────────────────────────────────
    public async Task<IReadOnlyList<BillingMasterListRowDto>> ListMasterListAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingMasterListRowDto>(
            _db,
            "EXEC dbo.usp_Billing_PatientMaster_List @TenantId = @TenantId, @DateFrom = @DateFrom, @DateTo = @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    // ── Child 8: Mics Report ────────────────────────────────────────────────────
    public async Task<IReadOnlyList<BillingMicsReportRowDto>> ListMicsReportAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingMicsReportRowDto>(
            _db,
            "EXEC dbo.usp_Billing_MicsReport_List @TenantId = @TenantId, @DateFrom = @DateFrom, @DateTo = @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    // ── Child 9: Claim Master List ──────────────────────────────────────────────
    public async Task<IReadOnlyList<BillingClaimMasterListRowDto>> ListClaimMasterListAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        _db.Database.SetCommandTimeout(300);
        return await SpListQuery.ExecAsync<BillingClaimMasterListRowDto>(
            _db,
            "EXEC dbo.usp_Billing_ClaimMasterList_List @TenantId = @TenantId, @DateFrom = @DateFrom, @DateTo = @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    // ── Child 11: Code Usage ────────────────────────────────────────────────────
    public async Task<IReadOnlyList<BillingCodeUsageRowDto>> ListCodeUsageAsync(
        int tenantId,
        string code,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingCodeUsageRowDto>(
            _db,
            "EXEC dbo.usp_Billing_CodeUsage_List @TenantId, @Code, @DateFrom, @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.NVarChar("@Code", code ?? string.Empty),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }
}

