using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace Accounts.Services.Services;

public sealed class BillingRozExcelService : IBillingRozExcelService
{
    private readonly ApplicationDbContext _db;
    private readonly IReferenceGeneratorService _references;

    public BillingRozExcelService(ApplicationDbContext db, IReferenceGeneratorService references)
    {
        _db = db;
        _references = references;
    }

    public async Task<int> UploadBillingExcelAsync(int tenantId, IFormFile file, string? userId, CancellationToken ct = default)
    {
        if (file == null || file.Length == 0) return 0;
        int count = 0;

        using var stream = file.OpenReadStream();
        using var reader = new System.IO.StreamReader(stream);

        // Parse CSV or header line
        string? header = await reader.ReadLineAsync(ct);
        if (header == null) return 0;

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split(',');
            if (parts.Length < 3) continue;

            // Typical columns: Practice/Ref, Ins_Name, ChequeNo, Amount, Date
            var insName = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            var checkNo = parts.Length > 2 ? parts[2].Trim() : string.Empty;
            decimal.TryParse(parts.Length > 3 ? parts[3].Trim() : "0", out var amount);
            DateTime.TryParse(parts.Length > 4 ? parts[4].Trim() : "", out var transDate);
            if (transDate == default) transDate = DateTime.UtcNow;

            var refNo = await _references.AllocateReceiptReferenceAsync(tenantId, ct);

            var row = new BillingRoznamchaStaging
            {
                TenantId = tenantId,
                OrganizationId = tenantId,
                Ins_Name = insName,
                ChequeNo = checkNo,
                Amount = amount,
                Trans_Date = transDate,
                Ref = refNo,
                isSettled = false,
                CreatedBy = userId,
                CreatedDate = DateTime.UtcNow
            };
            _db.BillingRoznamchas.Add(row);
            count++;
        }

        await _db.SaveChangesAsync(ct);
        return count;
    }

    public async Task<IReadOnlyList<BillingRozExcelRowDto>> ListStagedAsync(
        int tenantId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        bool? isSettled = null,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BillingRozExcelRowDto>(
            _db,
            "EXEC dbo.usp_Billing_RozExcel_Staging_List @TenantId, @DateFrom, @DateTo, @IsSettled",
            ct,
            SpListQuery.TenantId(tenantId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo),
            SpListQuery.BitNullable("@IsSettled", isSettled));
    }

    public async Task<RoznamchaBankSettlementResult> SettleReceiptRozWithBankAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        string? userId,
        IReadOnlyList<long>? entryIds = null,
        CancellationToken ct = default)
    {
        if (dateTo < dateFrom)
            throw new ArgumentException("To date cannot be earlier than From date.");

        // A serializable transaction prevents two concurrent requests from consuming
        // the same bank row. The retry strategy is required by SQL Server resiliency.
        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            // Legacy LTAccount BillingService.SettledBankEntry: all org receipt rows in range
            // with UsdAmt > 0 (tenant-scoped here); no billing-category / approved / IsShow gate.
            var receiptTypeId = await _db.AccountsRoznamchaTypes.AsNoTracking()
                .Where(x => x.Code == "RECEIPT")
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(ct) ?? 2;

            const int settledStatusId = 20;
            var manualSettleScope = await RozManualSettleStatus.LoadScopeAsync(_db, tenantId, ct);
            var manualSettleStatusId = await RozManualSettleStatus.FindIdAsync(_db, "Receipt", ct);

            IQueryable<RoznamchaEntry> entryQuery = _db.RoznamchaEntries.Where(x =>
                x.TenantId == tenantId
                && x.RoznamchaTypeId == receiptTypeId
                && !x.IsDeleted
                && !x.IsSettled
                && x.TransDate >= dateFrom
                && x.TransDate <= dateTo
                && (x.UsdAmount ?? 0m) > 0m);

            if (entryIds is { Count: > 0 })
                entryQuery = entryQuery.Where(x => entryIds.Contains(x.Id));

            // Old SettledBankEntry loads receipts with no explicit order; SQL returns key order.
            var entries = await entryQuery
                .OrderBy(x => x.Id)
                .ToListAsync(ct);

            var bankRows = await _db.BankStatements
                .Where(x => x.TenantId == tenantId && !x.IsSettled)
                .OrderBy(x => x.Id)
                .ToListAsync(ct);

            var now = DateTime.UtcNow;
            var matched = 0;

            foreach (var entry in entries)
            {
                var openBanks = bankRows.Where(x => !x.IsSettled).ToList();
                var bank = LegacyAccountBankSettleMatch.PickBilling(entry, openBanks);
                if (bank == null) continue;

                var statementRef = bank.ReferenceNumber
                    ?? bank.BankRef
                    ?? bank.TransactionReferenceNumber
                    ?? $"LT-ST-{bank.Id}";

                BankStatementRozSettlement.ApplySettledReceiptLink(
                    bank, entry, userId, now, settledStatusId);

                entry.BankLtRef = statementRef;
                entry.EnterStatusId = entry.IsManual
                    && manualSettleStatusId.HasValue
                    && RozManualSettleStatus.Allows(manualSettleScope, entry.FromAccountId, entry.ToAccountId, bank.ChartAccountId)
                    ? manualSettleStatusId.Value
                    : settledStatusId;
                entry.IsSettled = true;
                entry.IsClosed = false;
                if (bank.ChartAccountId.HasValue)
                    entry.ToAccountId = bank.ChartAccountId.Value;
                entry.UpdatedByUserId = userId;
                entry.UpdatedOnUtc = now;
                _db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                {
                    TenantId = tenantId,
                    RoznamchaEntryId = entry.Id,
                    Action = "AutoSettledBank",
                    Notes = $"Auto settled with bank statement reference {statementRef}",
                    StatusId = entry.EnterStatusId,
                    ProcessedByUserId = userId,
                    ProcessedOnUtc = now
                });
                matched++;
            }

            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            var unmatched = entries.Count - matched;
            return new RoznamchaBankSettlementResult
            {
                EligibleCount = entries.Count,
                MatchedCount = matched,
                UnmatchedCount = unmatched,
                Summary = $"{matched} receipt(s) settled with bank; {unmatched} receipt(s) remain unmatched."
            };
        });
    }

    private static bool MatchesStagingRow(RoznamchaEntry entry, BillingRoznamchaStaging staging)
    {
        var entryAmount = entry.UsdAmount.GetValueOrDefault() > 0m
            ? entry.UsdAmount!.Value
            : entry.Amount.GetValueOrDefault();
        if (!string.IsNullOrWhiteSpace(staging.Ref)
            && string.Equals(entry.Ref?.Trim(), staging.Ref.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        var instrument = (entry.InstrumentNo ?? entry.EobCheckNo)?.Trim();
        var cheque = staging.ChequeNo?.Trim();
        if (string.IsNullOrWhiteSpace(instrument) || string.IsNullOrWhiteSpace(cheque))
            return false;
        if (!string.Equals(instrument, cheque, StringComparison.OrdinalIgnoreCase))
            return false;
        if (staging.Amount.HasValue && Math.Abs(entryAmount - staging.Amount.Value) >= 0.01m)
            return false;
        if (staging.Trans_Date.HasValue
            && entry.TransDate != DateOnly.FromDateTime(staging.Trans_Date.Value.Date))
            return false;
        return true;
    }

    public async Task<bool> DeleteStagedAsync(int tenantId, int id, CancellationToken ct = default)
    {
        var row = await _db.BillingRoznamchas
            .FirstOrDefaultAsync(x => (x.TenantId == tenantId || x.OrganizationId == tenantId) && x.Id == id && x.isSettled != true, ct);
        if (row == null) return false;

        _db.BillingRoznamchas.Remove(row);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<BillingRozExcelSummaryDto> GetSummaryAsync(int tenantId, CancellationToken ct = default)
    {
        var rows = await _db.BillingRoznamchas.AsNoTracking()
            .Where(x => x.TenantId == tenantId || x.OrganizationId == tenantId)
            .ToListAsync(ct);

        var total = rows.Count;
        var settled = rows.Count(x => x.isSettled == true);
        var pending = total - settled;
        var totalAmt = rows.Sum(x => x.Amount ?? 0);
        var settledAmt = rows.Where(x => x.isSettled == true).Sum(x => x.Amount ?? 0);
        var pendingAmt = totalAmt - settledAmt;

        return new BillingRozExcelSummaryDto
        {
            TotalImported = total,
            PendingSettlement = pending,
            SettledCount = settled,
            TotalAmount = totalAmt,
            SettledAmount = settledAmt,
            PendingAmount = pendingAmt
        };
    }
}

