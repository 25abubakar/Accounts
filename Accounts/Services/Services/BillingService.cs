using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class BillingService : IBillingService
{
    private readonly ApplicationDbContext _db;
    private readonly IBillingRozExcelService _rozExcel;
    private readonly IRoznamchaService _roznamcha;

    public BillingService(ApplicationDbContext db, IBillingRozExcelService rozExcel, IRoznamchaService roznamcha)
    {
        _db = db;
        _rozExcel = rozExcel;
        _roznamcha = roznamcha;
    }

    public async Task<IReadOnlyList<BillingReceiptRozListRow>> ListBillingReceiptRozAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        if (!await BillingCategoryResolver.IsBillingRozEnabledAsync(_db, tenantId, ct))
            return [];

        return await SpListQuery.ExecAsync<BillingReceiptRozListRow>(
            _db,
            "EXEC dbo.usp_Billing_ReceiptRoz_List @TenantId, @DateFrom, @DateTo",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    public async Task<int> SettleReceiptRozAsync(
        int tenantId,
        BillingSettleRequest request,
        string? userId,
        CancellationToken ct = default)
    {
        if (!await BillingCategoryResolver.IsBillingRozEnabledAsync(_db, tenantId, ct))
            return 0;

        if (!request.DateFrom.HasValue || !request.DateTo.HasValue)
        {
            if (request.Ids.Count == 0)
                return 0;
            var dates = await BillingCategoryResolver.ApplyBillingCategoryFilter(
                    _db.RoznamchaEntries.AsNoTracking()
                        .Where(x => x.TenantId == tenantId && request.Ids.Contains(x.Id)),
                    _db,
                    tenantId,
                    (await BillingCategoryResolver.ResolveBillingCategoryIdAsync(_db, tenantId, ct))!.Value)
                .Select(x => x.TransDate)
                .ToListAsync(ct);
            if (dates.Count == 0)
                return 0;
            request.DateFrom = dates.Min();
            request.DateTo = dates.Max();
        }

        if (request.DateTo!.Value < request.DateFrom!.Value)
            return 0;

        // Legacy billing settlement runs through Roz Excel bank match (billing receipts only).
        var result = await _rozExcel.SettleReceiptRozWithBankAsync(
            tenantId,
            request.DateFrom.Value,
            request.DateTo.Value,
            userId,
            request.Ids.Count > 0 ? request.Ids : null,
            ct);
        return result.MatchedCount;
    }

    public async Task<int> UnsettleReceiptRozAsync(
        int tenantId,
        List<long> ids,
        string? userId,
        CancellationToken ct = default)
    {
        if (ids.Count == 0) return 0;
        var billingCategoryId = await BillingCategoryResolver.ResolveBillingCategoryIdAsync(_db, tenantId, ct);
        if (!billingCategoryId.HasValue)
            return 0;

        var scopedIds = await BillingCategoryResolver.ApplyBillingCategoryFilter(
                _db.RoznamchaEntries.AsNoTracking()
                    .Where(x => x.TenantId == tenantId && ids.Contains(x.Id)),
                _db,
                tenantId,
                billingCategoryId.Value)
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (scopedIds.Count == 0)
            return 0;

        var count = await _roznamcha.ReversePaymentSettlementAsync(
            2,
            scopedIds,
            "Billing receipt unsettle.",
            ct);

        var refs = await _db.RoznamchaEntries.AsNoTracking()
            .Where(x => scopedIds.Contains(x.Id) && x.Ref != null && x.Ref != "")
            .Select(x => x.Ref!)
            .Distinct()
            .ToListAsync(ct);
        if (refs.Count > 0)
        {
            var now = DateTime.UtcNow;
            var stagedRows = await _db.BillingRoznamchas
                .Where(x => (x.TenantId == tenantId || x.OrganizationId == tenantId)
                    && x.isSettled == true
                    && x.Ref != null
                    && refs.Contains(x.Ref))
                .ToListAsync(ct);
            foreach (var stagedRow in stagedRows)
            {
                stagedRow.isSettled = false;
                stagedRow.StatusId = null;
                stagedRow.UpdatedBy = userId;
                stagedRow.UpdatedDate = now;
            }

            await _db.SaveChangesAsync(ct);
        }

        return count;
    }

    public async Task<bool> UpdateStatusAsync(
        int tenantId,
        long id,
        int statusId,
        string? remarks,
        string? userId,
        CancellationToken ct = default)
    {
        if (!await IsBillingScopedEntryAsync(tenantId, id, ct))
            return false;
        var entry = await _db.RoznamchaEntries.FirstAsync(x => x.TenantId == tenantId && x.Id == id, ct);

        entry.EnterStatusId = statusId;
        if (!string.IsNullOrWhiteSpace(remarks))
        {
            entry.Remarks = remarks;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> TransferAccountAsync(
        int tenantId,
        long id,
        int transferAccountId,
        string? userId,
        CancellationToken ct = default)
    {
        if (!await IsBillingScopedEntryAsync(tenantId, id, ct))
            return false;
        var entry = await _db.RoznamchaEntries.FirstAsync(x => x.TenantId == tenantId && x.Id == id, ct);

        var targetAccount = await _db.AccountsChartAccounts
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == transferAccountId, ct);
        if (targetAccount == null) return false;

        entry.FromAccountId = transferAccountId;
        if (targetAccount.CategoryId.HasValue)
        {
            entry.CategoryId = targetAccount.CategoryId.Value;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> AddProcessLogAsync(
        int tenantId,
        BillingProcessLogRequest request,
        string? userId,
        CancellationToken ct = default)
    {
        if (!await IsBillingScopedEntryAsync(tenantId, request.EntryId, ct))
            return false;
        var entry = await _db.RoznamchaEntries.FirstAsync(x => x.TenantId == tenantId && x.Id == request.EntryId, ct);

        if (request.StatusId.HasValue)
        {
            entry.EnterStatusId = request.StatusId.Value;
        }

        if (!string.IsNullOrWhiteSpace(request.CheckNo))
        {
            entry.EobCheckNo = request.CheckNo.Trim();
        }

        if (!string.IsNullOrWhiteSpace(request.Remarks))
        {
            entry.Remarks = request.Remarks.Trim();
        }

        // Store log in RoznamchaEntryProcessLogs if available
        var log = new RoznamchaEntryProcessLog
        {
            TenantId = tenantId,
            RoznamchaEntryId = entry.Id,
            Action = "UpdateReceipt",
            Notes = request.Remarks,
            ProcessedByUserId = userId,
            ProcessedOnUtc = DateTime.UtcNow
        };
        _db.RoznamchaEntryProcessLogs.Add(log);

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> UpdateBankRefAsync(int tenantId, long id, string? bankLtRef, string? comments, string? userId, CancellationToken ct = default)
    {
        if (!await IsBillingScopedEntryAsync(tenantId, id, ct))
            return false;

        var entry = await _db.RoznamchaEntries.FirstOrDefaultAsync(x =>
            x.TenantId == tenantId && x.Id == id && !x.IsDeleted, ct);
        if (entry == null) return false;

        var cleaned = (bankLtRef ?? string.Empty).Replace("\t", "").Replace(" ", "").Trim();
        if (cleaned.Length > 100) cleaned = cleaned[..100];
        var comment = string.IsNullOrWhiteSpace(comments) ? null : comments.Trim();
        if (!string.IsNullOrWhiteSpace(cleaned) && string.IsNullOrWhiteSpace(comment))
            throw new InvalidOperationException("A comment is required for manual settlement.");

        entry.BankLtRef = string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
        entry.UpdatedByUserId = userId;
        entry.UpdatedOnUtc = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(cleaned) && cleaned.Contains("SA-CO-", StringComparison.OrdinalIgnoreCase))
        {
            var copay = await _db.CopayStatements.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Ref == cleaned, ct);
            if (copay != null)
            {
                copay.IsSettled = true;
                copay.IsManual = true;
                copay.StatusId = 1083;
                copay.CopayRef = entry.Ref;
                copay.MatchedRoznamchaEntryId = entry.Id;
                copay.UpdatedByUserId = userId;
                copay.UpdatedOnUtc = DateTime.UtcNow;
            }

            entry.IsSettled = true;
            entry.IsManual = true;
            entry.EnterStatusId = 1084;
            _db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
            {
                TenantId = tenantId,
                RoznamchaEntryId = entry.Id,
                Action = "ManualSettledCopay",
                Notes = $"Manual settled with copay reference {cleaned}. {comment}",
                StatusId = 1084,
                ProcessedByUserId = userId,
                ProcessedOnUtc = DateTime.UtcNow
            });
        }
        else if (!string.IsNullOrWhiteSpace(cleaned))
        {
            var bank = await _db.BankStatements.FirstOrDefaultAsync(x =>
                x.TenantId == tenantId && (x.ReferenceNumber == cleaned || x.BankRef == cleaned), ct);
            if (bank != null)
            {
                bank.IsSettled = true;
                bank.IsManual = true;
                bank.AccountNumber = entry.Ref;
                bank.MatchedRoznamchaEntryId = entry.Id;
                bank.UpdatedByUserId = userId;
                bank.UpdatedOnUtc = DateTime.UtcNow;
                var manualSettleStatusId = await RozManualSettleStatus.ResolveWriteStatusIdAsync(
                    _db, tenantId, "Receipt", RozManualSettleStatus.SettledStatusId, ct,
                    entry.FromAccountId, entry.ToAccountId, bank.ChartAccountId);
                entry.IsSettled = true;
                entry.EnterStatusId = manualSettleStatusId;
                _db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                {
                    TenantId = tenantId,
                    RoznamchaEntryId = entry.Id,
                    Action = "ManualSettledBank",
                    Notes = $"Manual settled with bank statement reference {cleaned}. {comment}",
                    StatusId = manualSettleStatusId,
                    ProcessedByUserId = userId,
                    ProcessedOnUtc = DateTime.UtcNow
                });
            }

            entry.IsManual = true;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<bool> IsBillingScopedEntryAsync(int tenantId, long entryId, CancellationToken ct)
    {
        var billingCategoryId = await BillingCategoryResolver.ResolveBillingCategoryIdAsync(_db, tenantId, ct);
        if (!billingCategoryId.HasValue)
            return false;

        return await BillingCategoryResolver.ApplyBillingCategoryFilter(
                _db.RoznamchaEntries.Where(x => x.TenantId == tenantId && x.Id == entryId),
                _db,
                tenantId,
                billingCategoryId.Value)
            .AnyAsync(ct);
    }
}

