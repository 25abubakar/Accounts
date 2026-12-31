using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services;
using Accounts.Services.Interfaces;
using ExcelDataReader;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Globalization;

namespace Accounts.Services.Services;

public sealed class RoznamchaService(
    ApplicationDbContext db,
    ICurrentUserService current,
    IReferenceGeneratorService references,
    IFileStorageService files,
    ILibraryService library,
    ISaleRoznamchaInventoryService saleRoznamchaInventory) : IRoznamchaService
{
    public async Task<IReadOnlyList<RoznamchaEntryDto>> ListAsync(int entryTypeId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        EnsureEntryType(entryTypeId);
        var query = EntryQuery().Where(x => x.EntryTypeId == entryTypeId && !x.IsDeleted);
        if (from.HasValue) query = query.Where(x => x.TransactionDate >= from.Value);
        if (to.HasValue) query = query.Where(x => x.TransactionDate <= to.Value);
        return await query.OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.Id).ToListAsync(ct);
    }

    public async Task<RoznamchaEntryDto?> GetAsync(long id, CancellationToken ct = default)
    {
        var row = await EntryQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row == null)
            return null;
        await EnrichEntryDtoAsync(row, ct);
        return row;
    }

    public Task<RoznamchaEntryDto> CreateAsync(int entryTypeId, SaveRoznamchaEntryRequest request, CancellationToken ct = default) =>
        CreateCoreAsync(entryTypeId, request, true, ct);

    private async Task<RoznamchaEntryDto> CreateCoreAsync(int entryTypeId, SaveRoznamchaEntryRequest request, bool pairInternalTransfer, CancellationToken ct)
    {
        EnsureEntryType(entryTypeId);
        await ValidateAsync(entryTypeId, request, ct);
        await ValidateLibraryDocumentsAsync(request.LibraryDocumentIds ?? [], ct);
        var isTransfer = pairInternalTransfer
            && await IsInternalTransferAsync(request.TransactionTypeId, ct)
            && await RozInternalTransferRules.BothAccountsAreStatementAsync(
                db, current.TenantId, request.FromAccountId, request.ToAccountId, ct);
        if (isTransfer && request.ProductId.HasValue)
            throw new InvalidOperationException("An internal account transfer cannot also post an inventory purchase.");
        var gross = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        if (isTransfer) gross = entryTypeId == 1 ? -decimal.Abs(gross) : decimal.Abs(gross);
        var taxRate = request.TaxRate.GetValueOrDefault();
        if (taxRate < 0 || taxRate > 100) throw new InvalidOperationException("Tax rate must be between 0 and 100.");
        var tax = request.TaxTypeId.HasValue || taxRate > 0
            ? decimal.Round(gross * taxRate / 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;
        var net = gross - tax;
        var isUsd = await IsUsdCurrencyAsync(request.CurrencyId, ct);

        var row = new RoznamchaEntry
        {
            TenantId = current.TenantId,
            SNo = await db.RoznamchaEntries.CountAsync(ct) + 1,
            RoznamchaTypeId = await ResolveRoznamchaTypeIdAsync(entryTypeId, ct)
                ?? throw new InvalidOperationException("The requested Payment/Receipt type is not configured."),
            TransTypeId = request.TransactionTypeId ?? entryTypeId,
            CreatedByUserId = current.UserId,
            CreatedOnUtc = DateTime.UtcNow
        };
        if (isTransfer) row.InternalTransferGroupId = Guid.NewGuid();
        if (!request.EntryStatusId.HasValue)
            request.EntryStatusId = await ResolveDefaultEnteredStatusIdAsync(entryTypeId, ct);
        Apply(row, request, net, tax, isUsd);
        await ExecuteInTransactionAsync(async () =>
        {
            await AcquireJournalReferenceLockAsync(ct);
            // Lot allocation must run under the same tenant-scoped application
            // lock as reference allocation. Concurrent purchases of the same
            // product therefore receive different new lot numbers.
            await ApplyEMarketingRozMetadataAsync(entryTypeId, row, request, ct);
            row.Ref = entryTypeId == 1
                ? await references.AllocatePaymentReferenceAsync(current.TenantId, ct)
                : await references.AllocateReceiptReferenceAsync(current.TenantId, ct);
            var counterpart = isTransfer ? await NewTransferCounterpartAsync(row, entryTypeId, ct) : null;
            if (counterpart != null)
                await RozInternalTransferRules.ApplyVisibilityAsync(db, row, counterpart, ct);
            await EnsureEnteredStatusAsync(row, entryTypeId, ct);
            if (counterpart != null)
                await EnsureEnteredStatusAsync(counterpart, entryTypeId == 1 ? 2 : 1, ct);
            db.RoznamchaEntries.Add(row);
            if (counterpart != null)
            {
                counterpart.SNo = row.SNo + 1;
                db.RoznamchaEntries.Add(counterpart);
            }
            await db.SaveChangesAsync(ct);
            await ReconcileLibraryDocumentsAsync(row, request.LibraryDocumentIds ?? [], ct);
            await db.SaveChangesAsync(ct);
            if (!await ShouldDeferInventoryPostingAsync(entryTypeId, request, ct))
                await ApplyInventoryPurchaseFromPaymentAsync(entryTypeId, row, request, isUsd, ct);
            if (counterpart != null)
            {
                await ReconcileLibraryDocumentsAsync(counterpart, request.LibraryDocumentIds ?? [], ct);
                await AddProcessLogAsync(counterpart.Id, "Created", $"Internal transfer linked to {row.Ref} (entry {row.Id}).", ct);
            }
            await AddProcessLogAsync(row.Id, "Created", isTransfer ? "Linked internal transfer Payment/Receipt pair." : null, ct);
        }, ct);
        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Saved transaction could not be reloaded.");
    }

    public async Task<RoznamchaEntryDto> UpdateAsync(long id, int entryTypeId, SaveRoznamchaEntryRequest request, CancellationToken ct = default)
    {
        EnsureEntryType(entryTypeId);
        var row = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        if (row.RoznamchaTypeId != await ResolveRoznamchaTypeIdAsync(entryTypeId, ct))
            throw new KeyNotFoundException("Transaction was not found for the requested Payment/Receipt type.");
        if (row.IsSettled || await HasActiveSettlementAsync(row, ct))
            throw new InvalidOperationException("Settled transaction is final and cannot be edited. Reverse its settlement through the authorized Unsettle workflow first.");
        var inventoryPurchase = entryTypeId == 1
            ? await db.SaleRoznamchaStockReceipts.FirstOrDefaultAsync(x => x.RoznamchaEntryId == id, ct)
            : null;
        var counterpart = await FindTransferCounterpartAsync(row, ct);
        if (counterpart != null && (counterpart.IsSettled || await HasActiveSettlementAsync(counterpart, ct)))
            throw new InvalidOperationException("The linked internal transfer entry is locked; neither side can be edited.");
        await ValidateAsync(entryTypeId, request, ct);
        if (request.LibraryDocumentIds != null)
            await ValidateLibraryDocumentsAsync(request.LibraryDocumentIds, ct);
        var isTransfer = await IsInternalTransferAsync(request.TransactionTypeId, ct)
            && await RozInternalTransferRules.BothAccountsAreStatementAsync(
                db, current.TenantId, request.FromAccountId, request.ToAccountId, ct);
        if (row.InternalTransferGroupId.HasValue && !isTransfer)
            throw new InvalidOperationException("A linked internal transfer must remain Internal Transfer. Delete the pair before creating a different transaction type.");
        if (isTransfer && (request.ProductId.HasValue || inventoryPurchase != null))
            throw new InvalidOperationException("An internal account transfer cannot also post an inventory purchase.");
        var gross = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        if (isTransfer) gross = entryTypeId == 1 ? -decimal.Abs(gross) : decimal.Abs(gross);
        var taxRate = request.TaxRate.GetValueOrDefault();
        if (taxRate < 0 || taxRate > 100) throw new InvalidOperationException("Tax rate must be between 0 and 100.");
        var tax = request.TaxTypeId.HasValue || taxRate > 0 ? decimal.Round(gross * taxRate / 100m, 2) : 0m;
        var net = gross - tax;
        var isUsd = await IsUsdCurrencyAsync(request.CurrencyId, ct);
        row.RoznamchaTypeId = await ResolveRoznamchaTypeIdAsync(entryTypeId, ct);
        row.TransTypeId = request.TransactionTypeId ?? entryTypeId;
        row.UpdatedByUserId = current.UserId;
        row.UpdatedOnUtc = DateTime.UtcNow;
        Apply(row, request, net, tax, isUsd);
        await ExecuteInTransactionAsync(async () =>
        {
            await ApplyEMarketingRozMetadataAsync(entryTypeId, row, request, ct);
            if (isTransfer)
            {
                row.InternalTransferGroupId ??= Guid.NewGuid();
                if (counterpart == null)
                {
                    counterpart = await NewTransferCounterpartAsync(row, entryTypeId, ct);
                    db.RoznamchaEntries.Add(counterpart);
                }
                else await CopyTransferCounterpartAsync(row, counterpart, entryTypeId, ct);
                if (counterpart != null)
                    await RozInternalTransferRules.ApplyVisibilityAsync(db, row, counterpart, ct);
            }
            if (inventoryPurchase != null)
                await SynchronizeInventoryPurchaseAsync(inventoryPurchase, request, isUsd, ct);
            string? documentChanges = null;
            if (request.LibraryDocumentIds != null)
                documentChanges = await ReconcileLibraryDocumentsAsync(row, request.LibraryDocumentIds, ct);
            else
                row.IsFromLibrary = !string.IsNullOrWhiteSpace(row.LibRef) ||
                    await db.RoznamchaLibraryDocuments.AnyAsync(x => x.RoznamchaEntryId == row.Id, ct);
            await db.SaveChangesAsync(ct);
            if (counterpart != null)
            {
                if (request.LibraryDocumentIds != null)
                    await ReconcileLibraryDocumentsAsync(counterpart, request.LibraryDocumentIds, ct);
                await AddProcessLogAsync(counterpart.Id, "Updated", $"Internal transfer linked to {row.Ref} (entry {row.Id}).", ct);
            }
            await AddProcessLogAsync(row.Id, "Updated", documentChanges, ct);
        }, ct);
        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Updated transaction could not be reloaded.");
    }

    public async Task SoftDeleteAsync(long id, string? remarks = null, CancellationToken ct = default)
    {
        var row = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        var counterpart = await FindTransferCounterpartAsync(row, ct);
        var entries = counterpart == null ? new[] { row } : new[] { row, counterpart };
        foreach (var entry in entries)
        {
            if (entry.IsSettled || await HasActiveSettlementAsync(entry, ct))
                throw new InvalidOperationException("Settled transaction is final and cannot be deleted. Reverse its settlement through the authorized Unsettle workflow first.");
            await EnsureNotInventoryPostedAsync(entry.Id, "deleted", ct);
        }
        await ExecuteInTransactionAsync(async () =>
        {
            foreach (var entry in entries)
            {
                entry.IsDeleted = true;
                entry.IsApproved = false;
                entry.IsSettled = false;
                entry.IsLocked = false;
                entry.BankLtRef = null;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(remarks)) entry.Remarks = Clean(remarks, 2000);
                var processName = await RoznamchaStatusCatalog.ProcessForEntryAsync(db, entry.RoznamchaTypeId, ct);
                var deletedStatusId = await RoznamchaStatusCatalog.FindStatusIdAsync(db, processName, "Deleted", ct);
                if (deletedStatusId.HasValue)
                    entry.EnterStatusId = deletedStatusId.Value;
            }
            await db.SaveChangesAsync(ct);
            foreach (var entry in entries) await AddProcessLogAsync(entry.Id, "SoftDeleted", remarks, ct);
        }, ct);
    }

    public async Task RestoreSoftDeletedAsync(long id, CancellationToken ct = default)
    {
        var row = await db.RoznamchaEntries.FirstOrDefaultAsync(
                x => x.Id == id && x.TenantId == current.TenantId, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        if (!row.IsDeleted)
            throw new InvalidOperationException("This transaction is not deleted.");

        var entries = new List<RoznamchaEntry> { row };
        if (row.InternalTransferGroupId.HasValue)
        {
            var linked = await db.RoznamchaEntries
                .Where(x => x.TenantId == row.TenantId
                    && x.InternalTransferGroupId == row.InternalTransferGroupId
                    && x.Id != row.Id)
                .ToListAsync(ct);
            foreach (var linkedEntry in linked)
                entries.Add(linkedEntry);
        }

        await ExecuteInTransactionAsync(async () =>
        {
            foreach (var entry in entries.DistinctBy(x => x.Id).Where(x => x.IsDeleted))
            {
                entry.IsDeleted = false;
                entry.IsShow = true;
                var restoredStatus = await ResolveStatusBeforeSoftDeleteAsync(
                    entry.Id, entry.RoznamchaTypeId ?? 0, ct);
                if (restoredStatus.HasValue)
                    entry.EnterStatusId = restoredStatus.Value;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = DateTime.UtcNow;
                await AddProcessLogAsync(entry.Id, "Restored", null, ct, restoredStatus);
            }
            var restoredPair = entries.DistinctBy(x => x.Id).ToList();
            if (restoredPair.Count == 2)
                await RozInternalTransferRules.ApplyVisibilityAsync(db, restoredPair[0], restoredPair[1], ct);
            await db.SaveChangesAsync(ct);
        }, ct);
    }

    private async Task<int?> ResolveStatusBeforeSoftDeleteAsync(long entryId, int roznamchaTypeId, CancellationToken ct)
    {
        var deletedOn = await db.RoznamchaEntryProcessLogs.AsNoTracking()
            .Where(log => log.RoznamchaEntryId == entryId && log.Action == "SoftDeleted")
            .MaxAsync(log => (DateTime?)log.ProcessedOnUtc, ct);

        var priorStatusId = await db.RoznamchaEntryProcessLogs.AsNoTracking()
            .Where(log => log.RoznamchaEntryId == entryId
                && log.StatusId.HasValue
                && log.Action != "SoftDeleted"
                && (!deletedOn.HasValue || log.ProcessedOnUtc < deletedOn.Value))
            .OrderByDescending(log => log.ProcessedOnUtc)
            .Select(log => log.StatusId)
            .FirstOrDefaultAsync(ct);

        if (priorStatusId.HasValue)
            return priorStatusId;

        var processName = await RoznamchaStatusCatalog.ProcessForEntryAsync(db, roznamchaTypeId, ct);
        return await RoznamchaStatusCatalog.FindStatusIdAsync(db, processName, "Entered", ct);
    }

    public async Task<RoznamchaEntryDto> UpdateStatusAsync(long id, UpdateRoznamchaStatusRequest request, CancellationToken ct = default)
    {
        var row = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        if (await HasActiveSettlementAsync(row, ct))
            throw new InvalidOperationException("Settled transaction is final. Its status can only be changed through the authorized Unsettle workflow.");
        if (request.EntryStatusId.HasValue)
        {
            var processName = await RoznamchaStatusCatalog.ProcessForEntryAsync(db, row.RoznamchaTypeId, ct);
            var statusMeta = await RoznamchaStatusCatalog.Query(db, processName)
                .FirstOrDefaultAsync(x => x.Id == request.EntryStatusId, ct);
            if (statusMeta is null)
                throw new InvalidOperationException("Status is not configured for this process in Settings / Configuration.");
            if (IsApprovedStatusCode(statusMeta.Code))
                return await ApproveAsync(id, ct, request.Remarks);
            row.EnterStatusId = request.EntryStatusId;
            if (statusMeta.Code is "ENTERED" or "VERIFIED")
            {
                row.IsApproved = false;
                row.IsLocked = false;
            }
        }
        if (request.IsSettled is true)
        {
            var statementIds = await RozBankSettlementParity.LoadStatementAccountIdsAsync(db, row.TenantId, ct);
            if (RozBankSettlementParity.UsesStatementBankSettlement(row, statementIds)
                && !await RozBankSettlementParity.HasBankSettlementLinkAsync(db, row, ct))
                throw new InvalidOperationException(
                    "Statement entries settle only through bank match (Settle). Link a bank line first.");
        }
        if (request.IsSettled.HasValue) row.IsSettled = request.IsSettled.Value;
        if (request.IsShownHidden.HasValue) row.IsShow = !request.IsShownHidden.Value;
        if (request.IsLocked == false)
            await EnsureNotInventoryPostedAsync(id, "unlocked", ct);
        if (request.IsLocked.HasValue) row.IsLocked = request.IsLocked.Value;
        if (!string.IsNullOrWhiteSpace(request.Remarks)) row.Remarks = Clean(request.Remarks, 2000);
        row.UpdatedByUserId = current.UserId;
        row.UpdatedOnUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AddProcessLogAsync(row.Id, "StatusUpdated", request.Remarks, ct, row.EnterStatusId);
        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Updated transaction could not be reloaded.");
    }

    public async Task<bool> HasActiveSettlementAsync(long roznamchaEntryId, CancellationToken ct = default)
    {
        var row = await db.RoznamchaEntries.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == roznamchaEntryId && !x.IsDeleted, ct);
        return row != null && await HasActiveSettlementAsync(row, ct);
    }

    public async Task<RoznamchaEntryDto> ApproveAsync(
        long id,
        CancellationToken ct = default,
        string? remarks = null)
    {
        var row = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        if (row.IsSettled || await HasActiveSettlementAsync(row, ct))
            throw new InvalidOperationException("Settled transaction cannot be approved again. Reverse its settlement through the authorized Unsettle workflow first.");

        var processName = await RoznamchaStatusCatalog.ProcessForEntryAsync(db, row.RoznamchaTypeId, ct);
        var approvedStatusId = await RoznamchaStatusCatalog.Query(db, processName)
            .Where(status => status.Code == "APPROVED" || status.Code == "APPROVE")
            .Select(status => (int?)status.Id)
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Approved status is not configured for this process.");

        if (row.IsApproved && row.EnterStatusId == approvedStatusId)
            return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Approved transaction could not be reloaded.");

        // Record approval even when this same save also settles the journal.
        row.EnterStatusId = approvedStatusId;
        row.IsApproved = true;
        // Live old ApprovedSelectedEntry locks the row when status becomes Approved.
        row.IsLocked = true;
        row.UpdatedByUserId = current.UserId;
        row.UpdatedOnUtc = DateTime.UtcNow;

        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = current.TenantId,
            RoznamchaEntryId = row.Id,
            Action = "Approved",
            Notes = Clean(remarks, 2000),
            StatusId = approvedStatusId,
            ProcessedByUserId = current.UserId,
            ProcessedOnUtc = DateTime.UtcNow
        });
        await RozApprovalSettlement.TryMatchAsync(db, row, processName, current.UserId, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Approved transaction could not be reloaded.");
    }

    public async Task<RoznamchaBankSettlementResult> SettleWithBankMatchAsync(
        int roznamchaTypeId,
        string processName,
        IReadOnlyList<long>? entryIds,
        DateOnly dateFrom,
        DateOnly dateTo,
        string? comments,
        CancellationToken ct = default)
    {
        var approvedStatusId = await RoznamchaStatusCatalog.Query(db, processName)
            .Where(x => x.Code == "APPROVED" || x.Code == "APPROVE")
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct);
        var settledStatusId = await RoznamchaStatusCatalog.Query(db, processName)
            .Where(x => x.Code == "SETTLED")
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct) ?? 20;
        var manualSettleStatusId = await RozManualSettleStatus.FindIdAsync(db, processName, ct);
        var manualSettleScope = await RozManualSettleStatus.LoadScopeAsync(db, current.TenantId, ct);
        // Live old SettledAccountsEntryAsync: statement accounts with a bank account number,
        // ledger rows for that account, approved, not deleted.
        var statementAccountIds = await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.IsStatement && x.TenantId == current.TenantId && x.BankAccountNumber != null)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var creditCardStatementAccountIds = await RozInternalTransferRules.LoadCreditCardStatementAccountIdsAsync(
            db, current.TenantId, ct);

        var eligibleQuery = db.RoznamchaEntries.Where(x =>
            x.TenantId == current.TenantId &&
            !x.IsDeleted &&
            !x.IsSettled &&
            !x.IsMatchedCopay &&
            (x.IsShow ||
             (x.RoznamchaTypeId == 2 &&
              x.InternalTransferGroupId != null &&
              x.ToAccountId != null &&
              creditCardStatementAccountIds.Contains(x.ToAccountId.Value))) &&
            x.RoznamchaTypeId == roznamchaTypeId &&
            approvedStatusId.HasValue && x.EnterStatusId == approvedStatusId &&
            !db.BankStatements.Any(bank =>
                bank.MatchedRoznamchaEntryId == x.Id && bank.IsSettled));

        var query = eligibleQuery;
        if (entryIds is { Count: > 0 })
            query = query.Where(x => entryIds.Contains(x.Id));
        else
            query = query.Where(x => x.TransDate >= dateFrom && x.TransDate <= dateTo);

        // A pending billing receipt can still point to a clearing account until its credit is found.
        var billingCategory = processName == "Receipt"
            ? await BillingCategoryResolver.ResolveBillingCategoryIdAsync(db, current.TenantId, ct) : null;
        var billingIds = billingCategory.HasValue
            ? await BillingCategoryResolver.ApplyBillingCategoryFilter(query, db, current.TenantId, billingCategory.Value)
                .Where(x => x.UsdAmount > 0).Select(x => x.Id).ToListAsync(ct)
            : new List<long>();
        query = query.Where(x => billingIds.Contains(x.Id) ||
            (x.FromAccountId.HasValue && statementAccountIds.Contains(x.FromAccountId.Value)) ||
            (x.ToAccountId.HasValue && statementAccountIds.Contains(x.ToAccountId.Value)));
        // Old ledger order is TransDate, Id.
        var entries = await query.OrderBy(x => x.TransDate).ThenBy(x => x.Id).ToListAsync(ct);
        if (entries.Count == 0)
        {
            return new RoznamchaBankSettlementResult
            {
                Summary = await BuildSettleEligibilityMessageAsync(
                    roznamchaTypeId,
                    entryIds,
                    dateFrom,
                    dateTo,
                    approvedStatusId,
                    ct)
            };
        }

        var matched = 0;
        var consumedBankIds = new HashSet<long>();
        foreach (var entry in entries)
        {
            // Payment settles only on the From-account debit line. Receipt settles only
            // on the To-account credit line. An internal transfer therefore keeps two
            // bank refs: one debit ref and one credit ref.
            BankStatement? bankMatch = null;
            try
            {
                var billing = billingIds.Contains(entry.Id);
                bankMatch = billing
                    ? await RozApprovalSettlement.FindBillingMatchAsync(db, entry, automatic: false, ct) : null;
                if (!billing)
                {
                    var accountId = RozBankSettlementParity.StatementChartAccountId(entry);
                    if (accountId.HasValue && statementAccountIds.Contains(accountId.Value))
                        bankMatch = await FindBankStatementMatchAsync(entry, accountId.Value, consumedBankIds, ct);
                }

                // A legacy instrument lookup can also return a line already linked to another journal.
                if (bankMatch == null || bankMatch.IsSettled || consumedBankIds.Contains(bankMatch.Id) ||
                    (bankMatch.MatchedRoznamchaEntryId.HasValue && bankMatch.MatchedRoznamchaEntryId != entry.Id) ||
                    RozBankSettlementParity.IsClaimedByAnotherJournal(bankMatch, entry.Ref))
                {
                    continue;
                }

                var entryManualSettleStatusId = RozManualSettleStatus.Allows(
                    manualSettleScope, entry.FromAccountId, entry.ToAccountId, bankMatch.ChartAccountId)
                    ? manualSettleStatusId
                    : settledStatusId;
                RozApprovalSettlement.Apply(db, entry, bankMatch, settledStatusId, current.UserId, billing,
                    Clean(comments, 2000), automatic: processName == "Receipt", entryManualSettleStatusId);
                consumedBankIds.Add(bankMatch.Id);
                matched++;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                await RevertUnsavedSettleAsync(entry, bankMatch, ct);
            }
        }

        // Both sides and the audit log are tracked together. A second reconciliation
        // after commit can report failure despite the first save having succeeded.
        if (matched > 0)
            await db.SaveChangesAsync(ct);

        var unmatched = entries.Count - matched;
        var skippedSelected = entryIds is { Count: > 0 }
            ? Math.Max(0, entryIds.Distinct().Count() - entries.Count)
            : 0;
        var summary = matched > 0
            ? $"{matched} entr(y/ies) matched to bank statement and settled."
            : "No matching bank statement line was found. Old settle matches instrument number, or the same posting date and amount.";
        if (matched > 0 && (unmatched > 0 || skippedSelected > 0))
            summary += $" {unmatched + skippedSelected} selected entr(y/ies) were skipped.";

        return new RoznamchaBankSettlementResult
        {
            EligibleCount = entries.Count,
            MatchedCount = matched,
            UnmatchedCount = unmatched,
            Summary = summary
        };
    }

    public async Task<int> ReversePaymentSettlementAsync(
        int roznamchaTypeId,
        IReadOnlyList<long> entryIds,
        string reason,
        CancellationToken ct = default)
    {
        var ids = entryIds.Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
            throw new InvalidOperationException("Select at least one settled entry to reverse.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("A reversal reason is required.");

        var processName = roznamchaTypeId == 2 ? "Receipt" : "Payment";
        var approvedStatusId = await RoznamchaStatusCatalog.Query(db, processName)
            .Where(x => x.Code == "APPROVED" || x.Code == "APPROVE")
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct) ?? 18;

        var entries = await db.RoznamchaEntries
            .Where(x => ids.Contains(x.Id) && !x.IsDeleted && x.RoznamchaTypeId == roznamchaTypeId)
            .ToListAsync(ct);

        if (entries.Count != ids.Count)
            throw new InvalidOperationException("One or more selected entries were not found.");

        await ExecuteInTransactionAsync(async () =>
        {
            foreach (var entry in entries)
            {
                if (!await CanReverseSettlementAsync(entry, ct))
                    throw new InvalidOperationException(
                        $"{entry.Ref ?? $"Entry #{entry.Id}"} is not settled and cannot be reversed.");

                var bankRows = await LoadBankRowsForUnsettleAsync(entry, ct);

                entry.BankLtRef = null;
                entry.IsSettled = false;
                entry.IsManual = false;
                entry.IsApproved = true;
                entry.IsLocked = false;
                entry.EnterStatusId = approvedStatusId;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = DateTime.UtcNow;

                db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                {
                    TenantId = current.TenantId,
                    RoznamchaEntryId = entry.Id,
                    Action = "SettlementReversed",
                    Notes = Clean(reason, 2000),
                    StatusId = approvedStatusId,
                    ProcessedByUserId = current.UserId,
                    ProcessedOnUtc = DateTime.UtcNow
                });

                await ReleaseSettleHoldsAsync(entry.Id, bankRows.Select(x => x.Id).ToList(), ct);

                foreach (var bankRow in bankRows)
                    await ReverseBankLinkAsync(bankRow, entry, ids, ct);
            }

            try
            {
                // One atomic EF save, compatible with SQL Server's retrying execution strategy.
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex)
            {
                throw new InvalidOperationException(SettleHoldSaveError(ex), ex);
            }
        }, ct);
        return entries.Count;
    }

    private async Task RevertUnsavedSettleAsync(
        RoznamchaEntry entry,
        BankStatement? bankMatch,
        CancellationToken ct)
    {
        foreach (var log in db.ChangeTracker.Entries<RoznamchaEntryProcessLog>()
            .Where(item => item.State == EntityState.Added && item.Entity.RoznamchaEntryId == entry.Id)
            .ToList())
            log.State = EntityState.Detached;

        var entryState = db.Entry(entry);
        if (entryState.State != EntityState.Detached)
            await entryState.ReloadAsync(ct);

        if (bankMatch != null)
        {
            var bankState = db.Entry(bankMatch);
            if (bankState.State != EntityState.Detached)
                await bankState.ReloadAsync(ct);
        }
    }

    private async Task ReleaseSettleHoldsAsync(
        long entryId,
        IReadOnlyCollection<long> bankStatementIds,
        CancellationToken ct)
    {
        if (!db.Database.IsSqlServer())
            return;

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM dbo.BankSettleHold WHERE TenantId = {current.TenantId} AND RoznamchaEntryId = {entryId}",
            ct);

        foreach (var bankStatementId in bankStatementIds)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM dbo.BankSettleHold WHERE TenantId = {current.TenantId} AND BankStatementId = {bankStatementId}",
                ct);
        }
    }

    private static string SettleHoldSaveError(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("held", StringComparison.OrdinalIgnoreCase)
            ? "This bank entry is held and cannot be changed until the settle hold is released. Unsettle again. If it still fails, the hold is still blocking the bank line."
            : message;
    }

    private async Task<string> BuildSettleEligibilityMessageAsync(
        int roznamchaTypeId,
        IReadOnlyList<long>? entryIds,
        DateOnly dateFrom,
        DateOnly dateTo,
        int? approvedStatusId,
        CancellationToken ct)
    {
        static bool IsApprovedStatus(RoznamchaEntry row, int? approvedId) =>
            approvedId.HasValue && row.EnterStatusId == approvedId;

        if (entryIds is { Count: > 0 })
        {
            var selected = await db.RoznamchaEntries.AsNoTracking()
                .Where(x => entryIds.Contains(x.Id) && !x.IsDeleted && x.RoznamchaTypeId == roznamchaTypeId)
                .ToListAsync(ct);
            if (selected.Count == 0)
                return "Selected row(s) were not found for this payment/receipt type.";

            var alreadySettled = selected.Where(x => x.IsSettled).ToList();
            if (alreadySettled.Count == selected.Count)
            {
                var refs = string.Join(", ", alreadySettled.Take(3).Select(x => x.Ref ?? x.Id.ToString()));
                return alreadySettled.Count == 1
                    ? $"This entry is already settled with the bank (BankLT Ref: {alreadySettled[0].BankLtRef}). No second settle is required."
                    : $"All selected entries are already settled ({refs}). Settle only applies to Approved rows still waiting for a bank match.";
            }

            var statementAccountIds = await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.TenantId == current.TenantId && x.IsStatement && x.BankAccountNumber != null)
                .Select(x => x.Id)
                .ToListAsync(ct);
            var nonBank = selected.Where(x =>
                !x.FromAccountId.HasValue || !statementAccountIds.Contains(x.FromAccountId.Value))
                .Where(x => !x.ToAccountId.HasValue || !statementAccountIds.Contains(x.ToAccountId.Value))
                .ToList();
            if (nonBank.Count > 0)
                return "Cash/non-statement entries cannot be settled. Legacy ShowPayment settles only entries linked to a statement-enabled bank account.";

            var notApproved = selected.Where(x => !x.IsSettled && !IsApprovedStatus(x, approvedStatusId)).ToList();
            if (notApproved.Count > 0)
                return "Manual Settle requires Approved status. Use Approve first, or select pending Approved rows.";
        }
        else
        {
            var inRange = await db.RoznamchaEntries.AsNoTracking()
                .CountAsync(x => !x.IsDeleted && x.RoznamchaTypeId == roznamchaTypeId
                    && x.TransDate >= dateFrom && x.TransDate <= dateTo, ct);
            if (inRange == 0)
                return $"No payments/receipts fall in the date range {dateFrom:yyyy-MM-dd} to {dateTo:yyyy-MM-dd}. Widen the From/To dates and click the green Filter icon first.";

            var approvedWaiting = await db.RoznamchaEntries.AsNoTracking()
                .CountAsync(x => x.TenantId == current.TenantId
                    && !x.IsDeleted && !x.IsSettled && x.IsShow
                    && x.RoznamchaTypeId == roznamchaTypeId
                    && x.TransDate >= dateFrom && x.TransDate <= dateTo
                    && ((x.FromAccountId.HasValue && db.AccountsChartAccounts.Any(a =>
                            a.Id == x.FromAccountId.Value && a.TenantId == current.TenantId
                            && a.IsStatement && a.BankAccountNumber != null))
                        || (x.ToAccountId.HasValue && db.AccountsChartAccounts.Any(a =>
                            a.Id == x.ToAccountId.Value && a.TenantId == current.TenantId
                            && a.IsStatement && a.BankAccountNumber != null)))
                    && approvedStatusId.HasValue && x.EnterStatusId == approvedStatusId, ct);
            if (approvedWaiting == 0)
                return "No Approved bank entries exist in the filtered date range. Cash/non-statement entries are not settled; other rows must first be Processed to Approved.";
        }

        return "No approved payments/receipts are waiting for bank settlement (already settled or not approved).";
    }

    private async Task<BankStatement?> FindBankStatementMatchAsync(
        RoznamchaEntry entry,
        int chartAccountId,
        HashSet<long> consumedBankIds,
        CancellationToken ct)
    {
        // A manual retry must not reclaim a line consumed by an earlier approval.
        // Payment takes the debit line; receipt takes the credit line.
        var payment = entry.RoznamchaTypeId == 1;
        if (!string.IsNullOrWhiteSpace(entry.InstrumentNo))
        {
            var instrumentMatches = await db.BankStatements
                .Where(x => x.TenantId == current.TenantId
                    && x.ChartAccountId == chartAccountId
                    && !x.IsSettled && !x.IsMatched && !x.IsReversal && x.MatchedRoznamchaEntryId == null
                    && !consumedBankIds.Contains(x.Id)
                    && x.InstrumentNo == entry.InstrumentNo
                    && x.PostingDate == entry.TransDate
                    && (payment ? x.Debit > 0 : x.Credit > 0))
                .OrderBy(x => x.Id)
                .ToListAsync(ct);
            var amount = Math.Abs((entry.CurrencyId == 2 ? entry.UsdAmount : entry.Amount).GetValueOrDefault());
            return instrumentMatches.FirstOrDefault(x =>
                (payment ? x.Debit == amount : x.Credit == amount) &&
                !RozBankSettlementParity.IsClaimedByAnotherJournal(x, entry.Ref));
        }

        // Live old no-instrument match uses unsettled bank lines on this account.
        // Posting date is compared with the journal TransDate, not the screen filter.
        var candidates = await db.BankStatements
            .Where(x => x.TenantId == current.TenantId
                && x.ChartAccountId == chartAccountId
                && x.PostingDate == entry.TransDate
                && x.MatchedRoznamchaEntryId == null
                && !x.IsSettled && !x.IsMatched && !x.IsReversal)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        candidates.RemoveAll(x => consumedBankIds.Contains(x.Id)
            || RozBankSettlementParity.IsClaimedByAnotherJournal(x, entry.Ref));
        return LegacyAccountBankSettleMatch.Pick(entry, chartAccountId, candidates);
    }

    public async Task<EntryAttachmentDto> AddAttachmentAsync(long id, IFormFile file, string? remarks, CancellationToken ct = default)
    {
        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        var stored = await files.SaveAccountsFileAsync(
            current.TenantId,
            file,
            AccountsLegacyWwwrootFolder.Photos,
            ct);
        var row = new AccountsEntryDocument
        {
            TenantId = current.TenantId,
            RoznamchaEntryId = entry.Id,
            FileName = stored.FileName,
            StoredPath = stored.StoredPath,
            ContentType = stored.ContentType,
            FileSizeBytes = stored.FileSizeBytes,
            Remarks = Clean(remarks, 2000),
            DocumentReference = await references.DocumentReferenceAsync(current.TenantId, ct),
            UploadedByUserId = current.UserId
        };
        db.AccountsEntryDocuments.Add(row);
        entry.Attachment = stored.StoredPath;
        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    public async Task<IReadOnlyList<EntryAttachmentDto>> ListAttachmentsAsync(long id, CancellationToken ct = default)
    {
        var entry = await db.RoznamchaEntries.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Ref, x.Attachment, x.ImagePath, x.CreatedOnUtc })
            .FirstOrDefaultAsync(ct);
        if (entry == null)
            throw new KeyNotFoundException("Transaction was not found.");

        var documentRows = await db.AccountsEntryDocuments.AsNoTracking().Where(x => x.RoznamchaEntryId == id)
            .OrderByDescending(x => x.UploadedOnUtc)
            .Select(x => new { x.Id, x.RoznamchaEntryId, x.FileName, x.StoredPath, x.ContentType, x.FileSizeBytes, x.UploadedOnUtc, x.DocumentReference, x.Remarks })
            .ToListAsync(ct);

        var rows = documentRows.Select(x => new EntryAttachmentDto
        {
            Id = x.Id, EntryId = x.RoznamchaEntryId, FileName = x.FileName,
            ContentType = x.ContentType, FileSizeBytes = x.FileSizeBytes, UploadedOnUtc = x.UploadedOnUtc,
            DocumentReference = x.DocumentReference, Remarks = x.Remarks
        }).ToList();

        var coveredPaths = documentRows.Select(d => d.StoredPath).ToList();
        await AppendLegacyDocumentProcessAttachmentsAsync(entry.Id, entry.Ref, entry.CreatedOnUtc, coveredPaths, rows, ct);

        var legacyPath = FirstUncoveredLegacyStoragePath(
            entry.Attachment,
            entry.ImagePath,
            coveredPaths);
        if (legacyPath != null)
        {
            rows.Insert(0, new EntryAttachmentDto
            {
                Id = -entry.Id,
                EntryId = entry.Id,
                FileName = legacyPath,
                ContentType = GetAttachmentMimeType(legacyPath),
                FileSizeBytes = 0,
                UploadedOnUtc = entry.CreatedOnUtc,
                DocumentReference = entry.Ref,
                Remarks = "Attachment"
            });
        }

        return rows;
    }

    private async Task AppendLegacyDocumentProcessAttachmentsAsync(
        long entryId,
        string? entryRef,
        DateTime createdOnUtc,
        List<string?> coveredPaths,
        List<EntryAttachmentDto> rows,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entryRef))
            return;

        var trimmedRef = entryRef.Trim();
        var tenantId = current.TenantId;
        var processRows = await db.BillingDocumentProcesses.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.EntryRef == trimmedRef &&
                (tenantId <= 0 || row.TenantId == null || row.TenantId == tenantId))
            .OrderByDescending(row => row.Id)
            .Select(row => new
            {
                row.Id,
                row.D_Ref,
                row.Attachment,
                row.AttachmentPath,
                row.Remarks,
                row.CreatedDate
            })
            .ToListAsync(ct);

        foreach (var process in processRows)
        {
            var storedPath = ResolveDocumentProcessStoragePath(process.AttachmentPath, process.Attachment);
            if (string.IsNullOrWhiteSpace(storedPath))
                continue;
            if (coveredPaths.Any(path => StoragePathsEquivalent(path, storedPath)))
                continue;

            coveredPaths.Add(storedPath);
            var fileName = Path.GetFileName(NormalizeStoragePath(storedPath)) ?? storedPath;
            rows.Add(new EntryAttachmentDto
            {
                Id = RoznamchaLegacyAttachmentIds.EncodeDocumentProcess(process.Id),
                EntryId = entryId,
                FileName = fileName,
                ContentType = GetAttachmentMimeType(fileName),
                FileSizeBytes = 0,
                UploadedOnUtc = process.CreatedDate ?? createdOnUtc,
                DocumentReference = string.IsNullOrWhiteSpace(process.D_Ref) ? trimmedRef : process.D_Ref,
                Remarks = string.IsNullOrWhiteSpace(process.Remarks) ? "Legacy document" : process.Remarks
            });
        }
    }

    private static string? ResolveDocumentProcessStoragePath(string? attachmentPath, string? attachment) =>
        !string.IsNullOrWhiteSpace(attachmentPath)
            ? attachmentPath.Trim()
            : !string.IsNullOrWhiteSpace(attachment)
                ? attachment.Trim()
                : null;

    public async Task DeleteAttachmentAsync(long attachmentId, CancellationToken ct = default)
    {
        if (attachmentId < 0) return;
        var row = await db.AccountsEntryDocuments.FirstOrDefaultAsync(x => x.Id == attachmentId, ct)
            ?? throw new KeyNotFoundException("Attachment was not found.");
        db.AccountsEntryDocuments.Remove(row);
        await db.SaveChangesAsync(ct);
        await files.DeleteAccountsFileAsync(row.StoredPath, ct);
    }

    public async Task<(Stream Stream, string ContentType, string FileName)?> OpenAttachmentAsync(long attachmentId, CancellationToken ct = default)
    {
        if (attachmentId < 0)
        {
            if (RoznamchaLegacyAttachmentIds.TryDecodeDocumentProcess(attachmentId, out var documentProcessId))
                return await OpenDocumentProcessAttachmentAsync(documentProcessId, ct);
            return await OpenLegacyEntryFileForEntryIdAsync(-attachmentId, requireTenantMatch: false, ct);
        }

        var row = await db.AccountsEntryDocuments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId, ct);
        if (row != null)
        {
            var opened = await TryOpenStoredPathAsync(row.StoredPath, row.UploadedOnUtc, ct);
            if (opened != null)
                return (opened.Value.Stream, row.ContentType ?? opened.Value.ContentType, row.FileName);
        }

        var directEntry = await db.RoznamchaEntries.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId, ct);
        if (directEntry != null && !string.IsNullOrWhiteSpace(directEntry.Attachment))
        {
            var opened = await TryOpenStoredPathAsync(directEntry.Attachment, directEntry.CreatedOnUtc, ct);
            if (opened != null)
                return (opened.Value.Stream, GetAttachmentMimeType(directEntry.Attachment), directEntry.Attachment);
        }

        return null;
    }

    private async Task<(Stream Stream, string ContentType, string FileName)?> OpenDocumentProcessAttachmentAsync(
        int documentProcessId, CancellationToken ct)
    {
        var tenantId = current.TenantId;
        var row = await db.BillingDocumentProcesses.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == documentProcessId &&
                (tenantId <= 0 || x.TenantId == null || x.TenantId == tenantId))
            .Select(x => new { x.AttachmentPath, x.Attachment, x.CreatedDate, x.EntryRef })
            .FirstOrDefaultAsync(ct);
        if (row == null)
            return null;

        var storedPath = ResolveDocumentProcessStoragePath(row.AttachmentPath, row.Attachment);
        if (string.IsNullOrWhiteSpace(storedPath))
            return null;

        var opened = await TryOpenStoredPathAsync(storedPath, row.CreatedDate, ct);
        if (opened == null)
            return null;

        var fileName = Path.GetFileName(NormalizeStoragePath(storedPath)) ?? storedPath;
        return (opened.Value.Stream, opened.Value.ContentType, fileName);
    }

    public async Task<long?> ResolveRoznamchaEntryIdForAttachmentAsync(long attachmentId, CancellationToken ct = default)
    {
        if (attachmentId > 0)
        {
            return await db.AccountsEntryDocuments.AsNoTracking()
                .Where(x => x.Id == attachmentId && x.RoznamchaEntryId != null)
                .Select(x => x.RoznamchaEntryId)
                .FirstOrDefaultAsync(ct);
        }

        if (RoznamchaLegacyAttachmentIds.TryDecodeDocumentProcess(attachmentId, out var documentProcessId))
        {
            var tenantId = current.TenantId;
            var entryRef = await db.BillingDocumentProcesses.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == documentProcessId &&
                    (tenantId <= 0 || x.TenantId == null || x.TenantId == tenantId))
                .Select(x => x.EntryRef)
                .FirstOrDefaultAsync(ct);
            if (string.IsNullOrWhiteSpace(entryRef))
                return null;

            return await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Ref == entryRef.Trim() &&
                    (tenantId <= 0 || x.TenantId == tenantId))
                .OrderByDescending(x => x.Id)
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(ct);
        }

        var legacyEntryId = -attachmentId;
        if (legacyEntryId <= 0)
            return null;

        var exists = await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.Id == legacyEntryId, ct);
        return exists ? legacyEntryId : null;
    }

    private static bool StoragePathsEquivalent(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left)
        && !string.IsNullOrWhiteSpace(right)
        && string.Equals(NormalizeStoragePath(left), NormalizeStoragePath(right), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeStoragePath(string path) =>
        path.Replace('\\', '/').Trim().TrimStart('/');

    private static string GetAttachmentMimeType(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".xls" => "application/vnd.ms-excel",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".doc" => "application/msword",
            _ => "application/octet-stream"
        };
    }

    public async Task<IReadOnlyList<RoznamchaProcessLogDto>> ListProcessLogsAsync(long id, CancellationToken ct = default)
    {
        var entry = await db.RoznamchaEntries.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.Ref, x.RoznamchaTypeId })
            .FirstOrDefaultAsync(ct);
        if (entry == null)
            throw new KeyNotFoundException("Transaction was not found.");

        var processName = await RoznamchaStatusCatalog.ProcessForEntryAsync(db, entry.RoznamchaTypeId, ct);
        var statuses = await RoznamchaStatusCatalog.Query(db, processName).ToListAsync(ct);
        var statusById = statuses.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First());
        var rows = await db.RoznamchaEntryProcessLogs.AsNoTracking()
            .Where(x => x.RoznamchaEntryId == id)
            .OrderBy(x => x.ProcessedOnUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

        // Excel migration added synthetic "Imported" rows; legacy audit logs (LegacyLogId) are the source of truth.
        if (rows.Any(x => x.LegacyLogId.HasValue))
        {
            rows = rows
                .Where(x => !x.Action.Equals("Imported", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Older new-software builds wrote StatusUpdated and Approved a few milliseconds apart
        // for one approval click. Old LTAccount records one transition, so suppress only that
        // known duplicate presentation pair without deleting audit data.
        var displayRows = rows.Where((row, index) =>
        {
            if (!row.Action.Equals("StatusUpdated", StringComparison.OrdinalIgnoreCase)
                || index + 1 >= rows.Count)
                return true;
            var next = rows[index + 1];
            return !next.Action.Equals("Approved", StringComparison.OrdinalIgnoreCase)
                || next.ProcessedOnUtc - row.ProcessedOnUtc > TimeSpan.FromSeconds(10)
                || !string.Equals(next.ProcessedByUserId, row.ProcessedByUserId, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        var actorIds = displayRows.Select(x => x.ProcessedByUserId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var actorLabels = actorIds.Count == 0
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : (await db.Users.AsNoTracking()
                .Where(user => actorIds.Contains(user.Id))
                .Select(user => new { user.Id, user.UserName, user.Email })
                .ToListAsync(ct))
                .ToDictionary(
                    user => user.Id,
                    user => user.UserName ?? user.Email ?? "Unknown user",
                    StringComparer.OrdinalIgnoreCase);
        if (actorIds.Count > 0)
        {
            var staffActors = await db.Persons.AsNoTracking()
                .Where(person => actorIds.Contains(person.IdentityUserId))
                .Select(person => new
                {
                    person.IdentityUserId,
                    LoginId = person.Staff != null ? person.Staff.LoginId : person.LastLoginId
                })
                .ToListAsync(ct);
            foreach (var actor in staffActors)
                if (!string.IsNullOrWhiteSpace(actor.LoginId))
                    actorLabels[actor.IdentityUserId] = actor.LoginId.Trim();
        }

        RoznamchaStatusCatalog.Lookup? StatusForAction(string action, int index)
        {
            var normalized = action.Trim().ToUpperInvariant();
            if (normalized.StartsWith("STATUS:", StringComparison.Ordinal))
                normalized = normalized["STATUS:".Length..].Trim();
            else if (normalized == "STATUSUPDATED") return null;
            else if (normalized is "CREATED" or "ENTERED") normalized = "ENTERED";
            else if (normalized is "APPROVED" or "APPROVE") normalized = "APPROVED";
            else if (normalized.StartsWith("SETTLED", StringComparison.Ordinal)) normalized = "SETTLED";
            else if (normalized is "SETTLEMENTREVERSED" or "UNSETTLED") normalized = "APPROVED";

            return statuses.FirstOrDefault(candidate =>
                candidate.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                || candidate.Name.Equals(normalized, StringComparison.OrdinalIgnoreCase));
        }

        return displayRows.Select((x, index) =>
        {
            var status = x.StatusId.HasValue && statusById.TryGetValue(x.StatusId.Value, out var found)
                ? found
                : StatusForAction(x.Action, index);
            var rawActor = x.ProcessedByUserId ?? x.LegacyUpdatedByUserId;
            var actorLabel = !string.IsNullOrWhiteSpace(x.ProcessedByUserId)
                && actorLabels.TryGetValue(x.ProcessedByUserId, out var resolvedActor)
                    ? resolvedActor
                    : rawActor;
            if (Guid.TryParse(actorLabel, out _)) actorLabel = "Unknown user";
            return new RoznamchaProcessLogDto
            {
                // Imported LTAccount logs retain their original visible Id. The canonical
                // bigint key remains internal so new and legacy audit rows can coexist safely.
                Id = x.LegacyLogId ?? x.Id,
                EntryId = x.RoznamchaEntryId!.Value,
                ReferenceNo = x.LegacyEntryRef ?? entry.Ref,
                Action = x.Action,
                Notes = x.Notes,
                StatusId = x.StatusId,
                StatusName = status?.Name ?? x.Action,
                StatusColorCode = status?.ColorCode,
                StatusFontColor = status?.FontColor,
                RemindDate = x.RemindDate,
                UpdatedBy = actorLabel,
                ProcessedByUserId = x.ProcessedByUserId,
                ProcessedOnUtc = x.ProcessedOnUtc
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<LibraryDocumentLinkDto>> ListLibraryDocumentsAsync(long id, CancellationToken ct = default)
    {
        if (!await db.RoznamchaEntries.AsNoTracking().AnyAsync(x => x.Id == id && !x.IsDeleted, ct))
            throw new KeyNotFoundException("Transaction was not found.");
        return await LinkedLibraryDocumentsQuery(id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<LibraryDocumentLinkDto>> LinkLibraryDocumentsAsync(
        long id, IReadOnlyCollection<long> documentIds, CancellationToken ct = default)
    {
        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        var requested = documentIds.Where(x => x > 0).Distinct().ToArray();
        await ValidateLibraryDocumentsAsync(requested, ct);
        await ExecuteInTransactionAsync(async () =>
        {
            var existing = await db.RoznamchaLibraryDocuments.Where(x => x.RoznamchaEntryId == id)
                .Select(x => x.LibraryDocumentId).ToListAsync(ct);
            var added = requested.Except(existing).ToArray();
            if (added.Length == 0) return;
            foreach (var documentId in added)
                db.RoznamchaLibraryDocuments.Add(NewLibraryLink(id, documentId));
            await SyncEntryLibraryMetadataAsync(entry, existing.Concat(added).ToList(), ct);
            await AddProcessLogAsync(id, "Updated", LibraryChangeNotes(added, []), ct);
        }, ct);
        return await LinkedLibraryDocumentsQuery(id).ToListAsync(ct);
    }

    public async Task UnlinkLibraryDocumentAsync(long id, long documentId, CancellationToken ct = default)
    {
        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        var link = await db.RoznamchaLibraryDocuments.FirstOrDefaultAsync(
            x => x.RoznamchaEntryId == id && x.LibraryDocumentId == documentId, ct)
            ?? throw new KeyNotFoundException("Linked library document was not found.");
        await ExecuteInTransactionAsync(async () =>
        {
            db.RoznamchaLibraryDocuments.Remove(link);
            var remaining = await db.RoznamchaLibraryDocuments.AsNoTracking()
                .Where(x => x.RoznamchaEntryId == id && x.LibraryDocumentId != documentId)
                .OrderBy(x => x.Id).Select(x => x.LibraryDocumentId).ToListAsync(ct);
            await SyncEntryLibraryMetadataAsync(entry, remaining, ct);
            await AddProcessLogAsync(id, "Updated", LibraryChangeNotes([], [documentId]), ct);
        }, ct);
    }

    private Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
            return work();

        // A caller such as payable/receivable settlement may already own the
        // transaction. Reuse it so the reminder update and journal voucher
        // either commit together or roll back together.
        if (db.Database.CurrentTransaction != null)
            return work();

        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await work();
            await transaction.CommitAsync(ct);
        });
    }

    private async Task ValidateAsync(int entryTypeId, SaveRoznamchaEntryRequest request, CancellationToken ct)
    {
        if (request.FromAccountId <= 0 || request.ToAccountId <= 0)
            throw new InvalidOperationException("From and To accounts are required.");
        if (request.FromAccountId == request.ToAccountId)
            throw new InvalidOperationException("Cannot create transaction in the same account.");
        if (request.Amount == 0) throw new InvalidOperationException("Amount cannot be zero.");
        if (request.TransactionDate == default) throw new InvalidOperationException("Transaction date is required.");
        var count = await db.AccountsChartAccounts.AsNoTracking()
            .CountAsync(x => (x.Id == request.FromAccountId || x.Id == request.ToAccountId) && x.IsActive, ct);
        if (count != 2) throw new InvalidOperationException("From or To account was not found or is inactive.");
        if (request.CategoryId.HasValue && !await db.AccountsCategories.AsNoTracking().AnyAsync(x => x.Id == request.CategoryId && x.IsActive, ct))
            throw new InvalidOperationException("Category was not found or is inactive.");
        if (request.TransactionTypeId.HasValue && !await db.AccountsTransTypes.AsNoTracking().AnyAsync(x => x.Id == request.TransactionTypeId && x.IsActive, ct))
            throw new InvalidOperationException("Transaction type was not found or is inactive.");
        if (request.TransactionModeId.HasValue && !await db.AccountsTransModes.AsNoTracking().AnyAsync(x => x.Id == request.TransactionModeId && x.IsActive, ct))
            throw new InvalidOperationException("Transaction mode was not found or is inactive.");
        if (request.CurrencyId.HasValue && !await db.AccountsCurrencies.AsNoTracking().AnyAsync(x => x.Id == request.CurrencyId && x.IsActive, ct))
            throw new InvalidOperationException("Currency was not found or is inactive.");
        if (request.TaxTypeId.HasValue && !await db.AccountsTaxTypes.AsNoTracking().AnyAsync(x => x.Id == request.TaxTypeId && x.IsActive, ct))
            throw new InvalidOperationException("Tax type was not found or is inactive.");
        if (request.EntryStatusId.HasValue && !await RoznamchaStatusCatalog.Query(db, entryTypeId == 1 ? "Payment" : "Receipt")
                .AnyAsync(x => x.Id == request.EntryStatusId, ct))
            throw new InvalidOperationException("Status is not configured for this process in Settings / Configuration.");
        if (request.ProjectId.HasValue && !await db.AccountsProjects.AsNoTracking().AnyAsync(x => x.Id == request.ProjectId && x.IsActive, ct))
            throw new InvalidOperationException("Project was not found or is inactive.");
        if (entryTypeId == 1 && request.ProductId.HasValue)
        {
            if (request.ProductId.Value <= 0)
                throw new InvalidOperationException("Selected product is invalid.");
            if (request.Quantity < 0)
                throw new InvalidOperationException("Purchase quantity cannot be negative.");
            if (!request.CurrencyId.HasValue)
                throw new InvalidOperationException("Currency is required when purchasing a product.");
            if (!await db.SaleRoznamchaProducts.AsNoTracking()
                    .AnyAsync(x => x.Id == request.ProductId.Value && x.IsActive && !x.IsDeleted, ct))
                throw new InvalidOperationException("Selected inventory product was not found or is inactive.");
        }
    }

    private async Task ValidateLibraryDocumentsAsync(IEnumerable<long> documentIds, CancellationToken ct)
    {
        var ids = documentIds.Where(x => x > 0).Distinct().ToArray();
        if (ids.Length == 0) return;
        var count = await db.LibraryDocuments.AsNoTracking()
            .CountAsync(x => ids.Contains(x.Id) && x.IsActive && x.AssetKind == "Document", ct);
        if (count != ids.Length)
            throw new InvalidOperationException("One or more library documents were not found, inactive, or outside this tenant.");
    }

    private static string? LibraryChangeNotes(long[] added, long[] removed)
    {
        if (added.Length == 0 && removed.Length == 0) return null;
        var changes = new List<string>();
        if (added.Length > 0) changes.Add($"Linked library document IDs: {string.Join(", ", added)}");
        if (removed.Length > 0) changes.Add($"Unlinked library document IDs: {string.Join(", ", removed)}");
        return string.Join(". ", changes);
    }

    private async Task<string?> ReconcileLibraryDocumentsAsync(
        RoznamchaEntry entry, IEnumerable<long> documentIds, CancellationToken ct)
    {
        var requested = documentIds.Where(x => x > 0).Distinct().ToList();
        var existing = await db.RoznamchaLibraryDocuments
            .Where(x => x.RoznamchaEntryId == entry.Id).ToListAsync(ct);
        var removed = existing.Where(x => !requested.Contains(x.LibraryDocumentId)).ToArray();
        var added = requested.Except(existing.Select(x => x.LibraryDocumentId)).ToArray();
        db.RoznamchaLibraryDocuments.RemoveRange(removed);
        foreach (var documentId in added)
            db.RoznamchaLibraryDocuments.Add(NewLibraryLink(entry.Id, documentId));
        // A database query cannot see pending link changes until SaveChanges.
        await SyncEntryLibraryMetadataAsync(entry, requested, ct);
        return LibraryChangeNotes(added, removed.Select(x => x.LibraryDocumentId).ToArray());
    }

    private async Task SyncEntryLibraryMetadataAsync(RoznamchaEntry entry, List<long> documentIds, CancellationToken ct)
    {
        if (documentIds.Count == 0)
        {
            entry.LibRef = null;
            entry.IsFromLibrary = false;
            return;
        }

        var documents = await db.LibraryDocuments
            .Where(x => x.TenantId == current.TenantId && documentIds.Contains(x.Id))
            .ToListAsync(ct);
        documents = documentIds
            .Select(id => documents.FirstOrDefault(x => x.Id == id))
            .Where(x => x != null)
            .Cast<LibraryDocument>()
            .ToList();

        var references = documents.Select(doc =>
            string.IsNullOrWhiteSpace(doc.DocumentReference) ? $"Doc-{doc.Id}" : doc.DocumentReference.Trim());
        entry.LibRef = Clean(string.Join(", ", references), 80);
        entry.IsFromLibrary = true;

        var voucherDescription = Clean(entry.Descriptions, 2000);
        if (string.IsNullOrWhiteSpace(voucherDescription)) return;

        foreach (var document in documents)
        {
            if (!string.IsNullOrWhiteSpace(document.Description)) continue;
            document.Description = Clean(voucherDescription, 1000);
            document.UpdatedOnUtc = DateTime.UtcNow;
        }
    }

    private RoznamchaLibraryDocument NewLibraryLink(long entryId, long documentId) => new()
    {
        TenantId = current.TenantId,
        RoznamchaEntryId = entryId,
        LibraryDocumentId = documentId,
        CreatedByUserId = current.UserId,
        CreatedOnUtc = DateTime.UtcNow
    };

    private IQueryable<LibraryDocumentLinkDto> LinkedLibraryDocumentsQuery(long entryId) =>
        from link in db.RoznamchaLibraryDocuments.AsNoTracking()
        join document in db.LibraryDocuments.AsNoTracking() on link.LibraryDocumentId equals document.Id
        where link.RoznamchaEntryId == entryId
        orderby document.Id
        select new LibraryDocumentLinkDto
        {
            Id = document.Id,
            DocumentReference = document.DocumentReference ?? ("Doc-" + document.Id),
            Title = document.Title,
            OriginalFileName = document.OriginalFileName,
            ContentType = document.ContentType,
            FileSizeBytes = document.FileSizeBytes,
            DownloadUrl = $"/api/accounts/roznamcha/entry/{entryId}/library-documents/{document.Id}/download"
        };

    private Task<bool> IsInternalTransferAsync(int? transactionTypeId, CancellationToken ct) =>
        db.AccountsTransTypes.AsNoTracking().AnyAsync(x =>
            x.Id == transactionTypeId && x.IsActive && x.Code == "INTERNAL_TRANSFER", ct);

    private async Task<RoznamchaEntry?> FindTransferCounterpartAsync(RoznamchaEntry row, CancellationToken ct)
    {
        if (!row.InternalTransferGroupId.HasValue) return null;
        var linked = await db.RoznamchaEntries.Where(x => x.TenantId == row.TenantId &&
                x.InternalTransferGroupId == row.InternalTransferGroupId && x.Id != row.Id)
            .ToListAsync(ct);
        if (linked.Count != 1 || linked[0].IsDeleted)
            throw new InvalidOperationException("The linked internal transfer pair is incomplete. No changes were saved.");
        return linked[0];
    }

    private async Task<RoznamchaEntry> NewTransferCounterpartAsync(RoznamchaEntry row, int entryTypeId, CancellationToken ct)
    {
        await AcquireJournalReferenceLockAsync(ct);
        var counterpart = new RoznamchaEntry
        {
            TenantId = row.TenantId,
            SNo = await db.RoznamchaEntries.CountAsync(ct) + 1,
            Ref = entryTypeId == 1
                ? await references.AllocateReceiptReferenceAsync(current.TenantId, ct)
                : await references.AllocatePaymentReferenceAsync(current.TenantId, ct),
            CreatedByUserId = current.UserId,
            CreatedOnUtc = DateTime.UtcNow
        };
        await CopyTransferCounterpartAsync(row, counterpart, entryTypeId, ct);
        return counterpart;
    }

    private async Task AcquireJournalReferenceLockAsync(CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return;
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Journal reference allocation requires an active transaction.");
        var resource = $"Accounts:RoznamchaReference:{current.TenantId}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource},
                @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Could not allocate a journal reference. Please retry.', 1;
            """, ct);
    }

    private async Task CopyTransferCounterpartAsync(RoznamchaEntry source, RoznamchaEntry target, int sourceType, CancellationToken ct)
    {
        var targetType = sourceType == 1 ? 2 : 1;
        var typeId = await ResolveRoznamchaTypeIdAsync(targetType, ct)
            ?? throw new InvalidOperationException("Both Payment and Receipt types must be configured before saving an internal transfer.");
        if (source.EnterStatusId.HasValue && !await RoznamchaStatusCatalog.Query(db, targetType == 1 ? "Payment" : "Receipt")
                .AnyAsync(x => x.Id == source.EnterStatusId, ct))
            throw new InvalidOperationException("The status is not configured for the linked internal transfer process in Settings / Configuration.");
        target.InternalTransferGroupId = source.InternalTransferGroupId;
        target.RoznamchaTypeId = typeId;
        target.OldRef = source.OldRef;
        // Keep the same from/to as the source voucher so Receipt ROZ grid and bank
        // settlement match the Payment ROZ entry (sign differs; accounts do not).
        target.FromAccountId = source.FromAccountId;
        target.ToAccountId = source.ToAccountId;
        target.CategoryId = source.CategoryId;
        target.ProjectId = source.ProjectId;
        target.CustomerId = source.CustomerId;
        target.StaffId = source.StaffId;
        target.TransTypeId = source.TransTypeId;
        target.TransModeId = source.TransModeId;
        target.InstrumentDate = source.InstrumentDate;
        target.InstrumentNo = source.InstrumentNo;
        target.Descriptions = source.Descriptions;
        target.CurrencyId = source.CurrencyId;
        target.TaxTypeId = source.TaxTypeId;
        target.TaxRate = source.TaxRate;
        target.TaxAmt = -source.TaxAmt;
        target.Adjustment = -source.Adjustment;
        target.Amount = -source.Amount;
        target.UsdAmount = -source.UsdAmount;
        target.BalanceAmount = -source.BalanceAmount;
        target.Qty = source.Qty;
        target.Rate = source.Rate;
        target.EnterStatusId = source.EnterStatusId;
        target.Remarks = source.Remarks;
        target.BankRef = source.BankRef;
        // Each transfer side keeps the BankLT Ref from its own bank line.
        // Payment uses the From-account debit ref; receipt uses the To-account credit ref.
        target.TransDate = source.TransDate;
        target.IsShow = source.IsShow;
        await RozInternalTransferRules.ApplyVisibilityAsync(db, source, target, ct);
        // Counterpart settles only when its own bank line is matched, not when the payment side settles.
        target.IsSettled = false;
        target.LibRef = source.LibRef;
        target.IsLedger = source.IsLedger;
        target.IsManual = source.IsManual;
        if (target.Id != 0)
        {
            target.UpdatedByUserId = current.UserId;
            target.UpdatedOnUtc = DateTime.UtcNow;
        }
    }

    private async Task<bool> IsUsdCurrencyAsync(int? currencyId, CancellationToken ct) =>
        currencyId.HasValue && await db.AccountsCurrencies.AsNoTracking()
            .AnyAsync(x => x.Id == currencyId.Value && x.IsActive && x.Code == "USD", ct);

    private Task<int?> ResolveDefaultEnteredStatusIdAsync(int entryTypeId, CancellationToken ct)
    {
        var processName = entryTypeId == 1 ? "Payment" : "Receipt";
        return RoznamchaStatusCatalog.FindStatusIdAsync(db, processName, "Entered", ct);
    }

    private async Task EnsureEnteredStatusAsync(RoznamchaEntry entry, int entryTypeId, CancellationToken ct)
    {
        if (entry.IsDeleted || entry.EnterStatusId.HasValue)
            return;
        entry.EnterStatusId = await ResolveDefaultEnteredStatusIdAsync(entryTypeId, ct);
    }

    private static void Apply(RoznamchaEntry row, SaveRoznamchaEntryRequest request, decimal net, decimal tax, bool isUsd)
    {
        row.OldRef = Clean(request.OldReferenceNo, 80);
        row.CategoryId = request.CategoryId;
        row.FromAccountId = request.FromAccountId;
        row.ToAccountId = request.ToAccountId;
        row.CustomerId = request.CustomerId;
        row.StaffId = request.StaffId;
        row.TransModeId = request.TransactionModeId;
        row.InstrumentDate = request.InstrumentDate;
        row.InstrumentNo = Clean(request.InstrumentNo, 100);
        row.Descriptions = Clean(request.Description, 2000);
        row.CurrencyId = request.CurrencyId;
        row.TaxTypeId = request.TaxTypeId;
        row.TaxRate = request.TaxRate;
        row.TaxAmt = tax;
        row.Adjustment = decimal.Round(request.Adjustment, 2);
        row.Amount = isUsd ? 0 : net;
        row.UsdAmount = isUsd ? net : 0;
        row.BalanceAmount = net + request.Adjustment;
        row.Qty = request.Quantity;
        row.Rate = request.Rate;
        row.EnterStatusId = request.EntryStatusId;
        row.Remarks = Clean(request.Remarks, 2000);
        row.BankRef = Clean(request.BankReference, 100);
        row.BankLtRef = Clean(request.BankLTReference, 100);
        row.TransDate = request.TransactionDate;
        row.IsShow = !request.IsShownHidden;
        row.IsSettled = request.IsSettled;
        row.LibRef = Clean(request.LibraryReference, 80);
        row.IsLedger = request.IsLedger;
        row.IsManual = request.IsManual;
        row.ProjectId = request.ProjectId;
        row.ProductId = request.ProductId;
        row.LotNumber = Clean(request.LotNumber, 50);
        row.StockReceiptId = request.StockReceiptId;
    }

    private IQueryable<RoznamchaEntryDto> EntryQuery() =>
        from entry in db.RoznamchaEntries.AsNoTracking()
        join kind in db.AccountsRoznamchaTypes.AsNoTracking() on entry.RoznamchaTypeId equals kind.Id into kindRows
        from kind in kindRows.DefaultIfEmpty()
        join fromAccount in db.AccountsChartAccounts.AsNoTracking() on entry.FromAccountId equals fromAccount.Id into fromRows
        from fromAccount in fromRows.DefaultIfEmpty()
        join toAccount in db.AccountsChartAccounts.AsNoTracking() on entry.ToAccountId equals toAccount.Id into toRows
        from toAccount in toRows.DefaultIfEmpty()
        select new RoznamchaEntryDto
        {
            Id = entry.Id,
            InternalTransferGroupId = entry.InternalTransferGroupId,
            SerialNo = entry.SNo,
            ReferenceNo = entry.Ref,
            OldReferenceNo = entry.OldRef,
            EntryTypeId = kind == null ? 0 : kind.Code == "PAYMENT" ? 1 : kind.Code == "RECEIPT" ? 2 : 0,
            CategoryId = entry.CategoryId,
            FromAccountId = entry.FromAccountId,
            FromAccountName = fromAccount == null ? null : fromAccount.AccountName,
            ToAccountId = entry.ToAccountId,
            ToAccountName = toAccount == null ? null : toAccount.AccountName,
            TransactionTypeId = entry.TransTypeId,
            TransactionModeId = entry.TransModeId,
            InstrumentDate = entry.InstrumentDate,
            InstrumentNo = entry.InstrumentNo,
            CurrencyId = entry.CurrencyId,
            TaxTypeId = entry.TaxTypeId,
            TaxRate = entry.TaxRate,
            EntryStatusId = entry.EnterStatusId,
            ProjectId = entry.ProjectId,
            LotNumber = entry.LotNumber,
            StockReceiptId = entry.StockReceiptId,
            Amount = entry.Amount ?? 0,
            UsdAmount = entry.UsdAmount ?? 0,
            GrossAmount = (entry.Amount ?? 0) + (entry.UsdAmount ?? 0) + (entry.TaxAmt ?? 0),
            TaxAmount = entry.TaxAmt ?? 0,
            Adjustment = entry.Adjustment ?? 0,
            Quantity = entry.Qty ?? 0,
            Rate = entry.Rate ?? 0,
            TransactionDate = entry.TransDate,
            Description = entry.Descriptions,
            Remarks = entry.Remarks,
            BankReference = entry.BankRef,
            BankLTReference = entry.BankLtRef,
            IsFromLibrary = entry.IsFromLibrary,
            LibraryReference = entry.LibRef,
            LibraryDocuments = (from link in db.RoznamchaLibraryDocuments
                                join document in db.LibraryDocuments on link.LibraryDocumentId equals document.Id
                                where link.RoznamchaEntryId == entry.Id
                                orderby document.Id
                                select new LibraryDocumentLinkDto
                                {
                                    Id = document.Id,
                                    DocumentReference = document.DocumentReference ?? ("Doc-" + document.Id),
                                    Title = document.Title,
                                    OriginalFileName = document.OriginalFileName,
                                    ContentType = document.ContentType,
                                    FileSizeBytes = document.FileSizeBytes,
                                    DownloadUrl = "/api/accounts/roznamcha/entry/" + link.RoznamchaEntryId + "/library-documents/" + document.Id + "/download"
                                }).ToList(),
            IsApproved = entry.IsApproved,
            IsSettled = entry.IsSettled,
            IsShownHidden = !entry.IsShow,
            IsDeleted = entry.IsDeleted,
            IsLocked = entry.IsLocked,
            ProductId = entry.ProductId
                ?? db.SaleRoznamchaStockReceipts
                    .Where(purchase => purchase.RoznamchaEntryId == entry.Id)
                    .Select(purchase => (long?)purchase.ProductId)
                    .FirstOrDefault()
                ?? db.SaleRoznamchaStockReceipts
                    .Where(purchase => purchase.Id == entry.StockReceiptId)
                    .Select(purchase => (long?)purchase.ProductId)
                    .FirstOrDefault()
        };

    private async Task AddProcessLogAsync(
        long id, string action, string? notes, CancellationToken ct, int? statusId = null)
    {
        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = current.TenantId,
            RoznamchaEntryId = id,
            Action = action,
            Notes = Clean(notes, 2000),
            StatusId = statusId,
            ProcessedByUserId = current.UserId
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task<int?> ResolveRoznamchaTypeIdAsync(int entryTypeId, CancellationToken ct)
    {
        var code = entryTypeId == 1 ? "PAYMENT" : "RECEIPT";
        return await db.AccountsRoznamchaTypes.AsNoTracking()
            .Where(x => x.IsActive && x.Code == code)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct);
    }

    private static EntryAttachmentDto Map(AccountsEntryDocument row) => new()
    {
        Id = row.Id, EntryId = row.RoznamchaEntryId, FileName = row.FileName,
        ContentType = row.ContentType, FileSizeBytes = row.FileSizeBytes, UploadedOnUtc = row.UploadedOnUtc,
        DocumentReference = row.DocumentReference, Remarks = row.Remarks
    };

    private static bool IsEMarketingProjectName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        var normalized = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return normalized is "emarketing" or "lwonders" or "lalwonders";
    }

    private async Task<bool> IsEMarketingProjectAsync(int? projectId, CancellationToken ct)
    {
        if (!projectId.HasValue)
            return false;
        var name = await db.AccountsProjects.AsNoTracking()
            .Where(x => x.Id == projectId.Value)
            .Select(x => x.Name)
            .FirstOrDefaultAsync(ct);
        return IsEMarketingProjectName(name);
    }

    private async Task<bool> ShouldDeferInventoryPostingAsync(int entryTypeId, SaveRoznamchaEntryRequest request, CancellationToken ct) =>
        entryTypeId == 1 && await IsEMarketingProjectAsync(request.ProjectId, ct);

    private async Task ApplyEMarketingRozMetadataAsync(
        int entryTypeId,
        RoznamchaEntry row,
        SaveRoznamchaEntryRequest request,
        CancellationToken ct)
    {
        // Receipt Roznamcha is an independent accounting flow.  Inventory lots
        // are linked only from Payment Roznamcha purchases.
        if (entryTypeId != 1)
        {
            row.ProductId = null;
            row.StockReceiptId = null;
            row.LotNumber = null;
            return;
        }

        if (!await IsEMarketingProjectAsync(request.ProjectId, ct))
            return;

        if (request.StockReceiptId is long stockId && stockId > 0)
        {
            var receipt = await db.SaleRoznamchaStockReceipts.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == stockId && x.TenantId == current.TenantId, ct)
                ?? throw new InvalidOperationException("Selected inventory lot was not found.");
            if (request.ProductId.HasValue && request.ProductId.Value != receipt.ProductId)
                throw new InvalidOperationException("Selected lot does not belong to this product.");
            row.StockReceiptId = receipt.Id;
            row.ProductId = receipt.ProductId;
            row.LotNumber = !string.IsNullOrWhiteSpace(receipt.LotNumber)
                ? receipt.LotNumber
                : receipt.Reference;
            return;
        }

        row.StockReceiptId = null;
        var proposed = Clean(request.LotNumber, 50);
        if (!string.IsNullOrWhiteSpace(proposed) && await IsInventoryLotNumberTakenAsync(proposed, null, ct))
            proposed = null;
        // A new E-Marketing purchase does not know its platform/category/product
        // until the inventory completion form.  Keep it blank here instead of
        // persisting an account-derived placeholder; the inventory service writes
        // the authoritative product-aware lot in the same stock-posting transaction.
        row.LotNumber = proposed;
        await ApplyInventoryPurchaseLinesAsync(row, request, ct);
    }

    private async Task ApplyInventoryPurchaseLinesAsync(
        RoznamchaEntry row,
        SaveRoznamchaEntryRequest request,
        CancellationToken ct)
    {
        if (request.StockReceiptId is > 0)
        {
            row.InventoryPurchaseLinesJson = null;
            return;
        }

        var requested = request.InventoryPurchaseLines?
            .Where(line => line.ChartAccountId > 0)
            .ToList();
        if (requested == null || requested.Count == 0)
        {
            if (request.ToAccountId <= 0)
            {
                row.InventoryPurchaseLinesJson = null;
                return;
            }

            requested =
            [
                new PaymentRozInventoryPurchaseLineRequest
                {
                    ChartAccountId = request.ToAccountId,
                    Quantity = request.Quantity > 0 ? request.Quantity : 1,
                },
            ];
        }

        var ids = requested.Select(line => line.ChartAccountId).Distinct().ToArray();
        var accounts = await db.AccountsChartAccounts.AsNoTracking()
            .Where(account => account.TenantId == current.TenantId && ids.Contains(account.Id))
            .Select(account => new
            {
                account.Id,
                account.AccountName,
                account.AccountNumber,
                account.AccountCode,
            })
            .ToDictionaryAsync(account => account.Id, ct);

        var states = new List<PaymentRozInventoryPurchaseLineState>();
        foreach (var line in requested)
        {
            if (!accounts.TryGetValue(line.ChartAccountId, out var account))
                throw new InvalidOperationException($"Chart account {line.ChartAccountId} was not found.");
            states.Add(new PaymentRozInventoryPurchaseLineState
            {
                ChartAccountId = line.ChartAccountId,
                ProductName = account.AccountName,
                ProductCode = account.AccountNumber ?? account.AccountCode,
                Quantity = line.Quantity > 0 ? line.Quantity : 1,
            });
        }

        row.InventoryPurchaseLinesJson = PaymentRozInventoryPurchaseLines.Serialize(states);
    }

    private async Task<bool> IsInventoryLotNumberTakenAsync(string lotNumber, long? ignoreEntryId, CancellationToken ct)
    {
        var onReceipt = await db.SaleRoznamchaStockReceipts.AsNoTracking()
            .AnyAsync(x => x.TenantId == current.TenantId && x.LotNumber == lotNumber, ct);
        if (onReceipt)
            return true;
        return await db.RoznamchaEntries.AsNoTracking()
            .AnyAsync(x =>
                x.TenantId == current.TenantId
                && !x.IsDeleted
                && x.LotNumber == lotNumber
                && (!ignoreEntryId.HasValue || x.Id != ignoreEntryId.Value),
                ct);
    }

    private static string SanitizeInventoryLotPrefix(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "LOT";
        var cleaned = new string(raw.Trim().ToUpperInvariant()
            .Select(ch => ch is '/' or '\\' or ' ' ? '-' : ch)
            .Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_')
            .ToArray())
            .Trim('-');
        while (cleaned.Contains("--", StringComparison.Ordinal))
            cleaned = cleaned.Replace("--", "-", StringComparison.Ordinal);
        if (cleaned.Length == 0)
            return "LOT";
        return cleaned.Length > 24 ? cleaned[..24] : cleaned;
    }

    private async Task<string> GenerateInventoryLotNumberAsync(int? toAccountId, long? productId, CancellationToken ct)
    {
        string prefix = "LOT";
        if (toAccountId.GetValueOrDefault() > 0)
        {
            var accountId = toAccountId!.Value;
            var account = await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.Id == accountId && x.TenantId == current.TenantId)
                .Select(x => new { x.AccountCode, x.AccountNumber })
                .FirstOrDefaultAsync(ct);
            prefix = SanitizeInventoryLotPrefix(account?.AccountCode ?? account?.AccountNumber);
        }
        else if (productId.GetValueOrDefault() > 0)
        {
            var code = await db.SaleRoznamchaProducts.AsNoTracking()
                .Where(x => x.Id == productId!.Value && x.TenantId == current.TenantId)
                .Select(x => x.ProductCode)
                .FirstOrDefaultAsync(ct);
            prefix = SanitizeInventoryLotPrefix(code);
        }

        var today = BusinessClock.Today(BusinessClock.DefaultTimeZoneId);
        var dateToken = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var lotPrefix = $"{prefix}-{dateToken}-";

        var taken = await db.SaleRoznamchaStockReceipts.AsNoTracking()
            .Where(x => x.TenantId == current.TenantId && x.LotNumber != null && x.LotNumber.StartsWith(lotPrefix))
            .Select(x => x.LotNumber!)
            .ToListAsync(ct);
        var entryLots = await db.RoznamchaEntries.AsNoTracking()
            .Where(x => x.TenantId == current.TenantId && !x.IsDeleted && x.LotNumber != null && x.LotNumber.StartsWith(lotPrefix))
            .Select(x => x.LotNumber!)
            .ToListAsync(ct);
        var used = new HashSet<string>(taken.Concat(entryLots), StringComparer.OrdinalIgnoreCase);

        for (var sequence = 1; sequence < 10_000; sequence++)
        {
            var candidate = $"{lotPrefix}{sequence:D4}";
            if (!used.Contains(candidate))
                return candidate;
        }

        throw new InvalidOperationException("Could not allocate a unique inventory lot number for today.");
    }

    private async Task EnrichEntryDtoAsync(RoznamchaEntryDto row, CancellationToken ct)
    {
        if (!await IsEMarketingProjectAsync(row.ProjectId, ct))
            return;

        if (row.EntryTypeId == 1)
        {
            if (row.StockReceiptId.HasValue)
            {
                row.RequiresInventoryCompletion = false;
                return;
            }

            var qtyRow = await db.RoznamchaEntries.AsNoTracking()
                .Where(entry => entry.Id == row.Id)
                .Select(entry => new { entry.Qty, entry.ToAccountId })
                .FirstOrDefaultAsync(ct);
            var purchaseQty = qtyRow?.Qty ?? 0;
            if (purchaseQty > 0 && qtyRow?.ToAccountId is > 0)
            {
                var assigned = await db.SaleRoznamchaInventoryPlatformBatches.AsNoTracking()
                    .Where(batch => batch.TenantId == current.TenantId && batch.RoznamchaEntryId == row.Id)
                    .SumAsync(batch => batch.TotalQuantity, ct);
                row.RequiresInventoryCompletion = assigned < purchaseQty;
                return;
            }

            var hasReceipt = await db.SaleRoznamchaStockReceipts.AsNoTracking()
                .AnyAsync(x => x.RoznamchaEntryId == row.Id, ct);
            row.RequiresInventoryCompletion = !hasReceipt;
            return;
        }

    }

    public async Task<IReadOnlyList<PaymentRozInventoryLotDto>> ListPaymentInventoryLotsAsync(
        long? productId,
        int? toAccountId,
        int? fromAccountId,
        bool availableOnly,
        CancellationToken ct = default)
    {
        var query = db.SaleRoznamchaStockReceipts.AsNoTracking()
            .Where(x => x.TenantId == current.TenantId);
        if (availableOnly)
            query = query.Where(x => x.RemainingQuantity > 0);
        if (productId.GetValueOrDefault() > 0)
            query = query.Where(x => x.ProductId == productId!.Value);
        if (toAccountId.GetValueOrDefault() > 0)
        {
            var acctId = toAccountId!.Value;
            query = query.Where(x =>
                x.ToAccountId == acctId
                || db.RoznamchaEntries.Any(e =>
                    e.Id == x.RoznamchaEntryId
                    && e.TenantId == x.TenantId
                    && e.ToAccountId == acctId));
        }
        if (fromAccountId.GetValueOrDefault() > 0)
        {
            var acctId = fromAccountId!.Value;
            query = query.Where(x =>
                x.FromAccountId == acctId
                || x.ToAccountId == acctId
                || db.RoznamchaEntries.Any(e =>
                    e.Id == x.RoznamchaEntryId
                    && e.TenantId == x.TenantId
                    && (e.FromAccountId == acctId || e.ToAccountId == acctId)));
        }

        return await query
            .OrderByDescending(x => x.PurchasedDate)
            .ThenByDescending(x => x.Id)
            .Select(x => new PaymentRozInventoryLotDto
            {
                StockReceiptId = x.Id,
                ProductId = x.ProductId,
                LotNumber = x.LotNumber ?? x.Reference ?? $"LOT-{x.Id}",
                ProductCode = x.Product.ProductCode ?? "",
                ProductName = x.Product.Name,
                PurchasedQuantity = x.PurchasedQuantity,
                RemainingQuantity = x.RemainingQuantity,
                TotalPurchaseCost = x.TotalPurchaseCost,
                PurchasedDate = x.PurchasedDate,
            })
            .Take(500)
            .ToListAsync(ct);
    }

    public async Task<string> PreviewNextInventoryLotNumberAsync(
        long? productId,
        int? toAccountId,
        int? departmentAccountId,
        DateOnly? purchasedDate,
        CancellationToken ct = default)
    {
        var purchaseDate = purchasedDate ?? BusinessClock.Today(BusinessClock.DefaultTimeZoneId);

        if (toAccountId.GetValueOrDefault() > 0)
        {
            return await saleRoznamchaInventory.PreviewLotNumberForChartAccountAsync(
                toAccountId!.Value,
                departmentAccountId,
                purchaseDate,
                ct);
        }

        if (productId.GetValueOrDefault() > 0)
        {
            var catalog = await (
                from product in db.SaleRoznamchaProducts.AsNoTracking()
                join category in db.SaleRoznamchaProductCategories.AsNoTracking()
                    on product.ProductCategoryId equals category.Id
                where product.TenantId == current.TenantId
                      && product.Id == productId!.Value
                      && !product.IsDeleted
                      && product.IsActive
                select new
                {
                    ProductId = product.Id,
                    category.PlatformId,
                    ProductCategoryId = category.Id,
                })
                .FirstOrDefaultAsync(ct);
            if (catalog != null)
            {
                return await saleRoznamchaInventory.PreviewLotNumberAsync(
                    catalog.ProductId,
                    catalog.PlatformId,
                    catalog.ProductCategoryId,
                    purchaseDate,
                    ct);
            }
        }

        return await GenerateInventoryLotNumberAsync(toAccountId, productId, ct);
    }

    private async Task ApplyInventoryPurchaseFromPaymentAsync(
        int entryTypeId,
        RoznamchaEntry entry,
        SaveRoznamchaEntryRequest request,
        bool isUsd,
        CancellationToken ct)
    {
        if (entryTypeId != 1 || request.ProductId is not > 0 || !db.Database.IsRelational())
            return;
        if (!request.CurrencyId.HasValue)
            throw new InvalidOperationException("Currency is required when purchasing a product.");

        var quantity = decimal.Round(request.Quantity, 4, MidpointRounding.AwayFromZero);
        var total = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        var unitCost = request.Rate != 0
            ? decimal.Round(request.Rate, 2, MidpointRounding.AwayFromZero)
            : quantity > 0
                ? decimal.Round(total / quantity, 2, MidpointRounding.AwayFromZero)
                : total;
        try
        {
            await SpListQuery.ExecAsync<SaleRoznamchaCreatedId>(
                db,
                "EXEC dbo.usp_SaleRoznamcha_InventoryStockAdd @TenantId, @ProductId, @Reference, @Quantity, @UnitCost, @TotalPurchaseCost, @UsdAmount, @ExchangeRate, @CurrencyId, @FromAccountId, @ToAccountId, @PurchasedDate, @Description, @UserId, @RoznamchaEntryId, @LotNumber",
                ct,
                SpListQuery.TenantId(current.TenantId),
                SpListQuery.BigInt("@ProductId", request.ProductId.Value),
                SpListQuery.NVarChar("@Reference", entry.Ref),
                SpListQuery.Decimal("@Quantity", quantity),
                SpListQuery.Decimal("@UnitCost", unitCost),
                SpListQuery.Decimal("@TotalPurchaseCost", total),
                SpListQuery.DecimalNullable("@UsdAmount", isUsd ? total : null, 2),
                SpListQuery.DecimalNullable("@ExchangeRate", null, 6),
                SpListQuery.Int("@CurrencyId", request.CurrencyId.Value),
                SpListQuery.Int("@FromAccountId", request.FromAccountId),
                SpListQuery.IntNullable("@ToAccountId", request.ToAccountId),
                SpListQuery.Date("@PurchasedDate", request.TransactionDate),
                SpListQuery.NVarChar("@Description", request.Description?.Trim()),
                SpListQuery.NVarChar("@UserId", current.UserId),
                SpListQuery.BigIntNullable("@RoznamchaEntryId", entry.Id),
                SpListQuery.NVarChar("@LotNumber", entry.LotNumber));
            entry.IsLocked = true;
            await db.SaveChangesAsync(ct);
        }
        catch (SqlException ex) when (ex.Number is 51000 or 51001 or 2601 or 2627)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    private async Task EnsureNotInventoryPostedAsync(long entryId, string action, CancellationToken ct)
    {
        if (await db.SaleRoznamchaStockReceipts.AsNoTracking()
            .AnyAsync(x => x.RoznamchaEntryId == entryId, ct))
            throw new InvalidOperationException(
                $"This payment was posted from an inventory purchase and cannot be {action} here.");
    }

    private async Task SynchronizeInventoryPurchaseAsync(
        SaleRoznamchaStockReceipt purchase,
        SaveRoznamchaEntryRequest request,
        bool isUsd,
        CancellationToken ct)
    {
        if (request.ProductId.HasValue && request.ProductId.Value != purchase.ProductId)
            throw new InvalidOperationException("The product of an existing inventory purchase cannot be changed.");
        if (!request.CurrencyId.HasValue)
            throw new InvalidOperationException("Currency is required when updating an inventory purchase.");

        var quantity = decimal.Round(request.Quantity, 4, MidpointRounding.AwayFromZero);
        var soldQuantity = purchase.PurchasedQuantity - purchase.RemainingQuantity;
        if (quantity < soldQuantity)
            throw new InvalidOperationException(
                $"Purchased quantity cannot be less than the already sold quantity ({soldQuantity:#,##0.####}).");

        var nextRemaining = quantity - soldQuantity;
        var quantityDelta = nextRemaining - purchase.RemainingQuantity;
        var total = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        var unitCost = request.Rate != 0
            ? decimal.Round(request.Rate, 2, MidpointRounding.AwayFromZero)
            : quantity != 0
                ? decimal.Round(total / quantity, 2, MidpointRounding.AwayFromZero)
                : total;

        purchase.PurchasedQuantity = quantity;
        purchase.RemainingQuantity = nextRemaining;
        purchase.UnitCost = unitCost;
        purchase.TotalPurchaseCost = total;
        purchase.UsdAmount = isUsd ? total : null;
        purchase.CurrencyId = request.CurrencyId.Value;
        purchase.FromAccountId = request.FromAccountId;
        purchase.ToAccountId = request.ToAccountId;
        purchase.PurchasedDate = request.TransactionDate;
        purchase.Description = Clean(request.Description, 1000);

        if (quantityDelta == 0) return;

        var currentBalance = await db.SaleRoznamchaStockReceipts.AsNoTracking()
            .Where(x => x.ProductId == purchase.ProductId)
            .SumAsync(x => x.RemainingQuantity, ct);
        db.SaleRoznamchaInventoryMovements.Add(new SaleRoznamchaInventoryMovement
        {
            TenantId = current.TenantId,
            ProductId = purchase.ProductId,
            StockReceiptId = purchase.Id,
            MovementType = "PURCHASE_ADJUSTMENT",
            QuantityDelta = quantityDelta,
            BalanceAfter = currentBalance + quantityDelta,
            CreatedByUserId = current.UserId,
            CreatedOnUtc = DateTime.UtcNow
        });
    }

    private static void EnsureEntryType(int entryTypeId)
    {
        if (entryTypeId is not (1 or 2)) throw new InvalidOperationException("Entry type must be Payment (1) or Receipt (2).");
    }

    private static bool IsDescriptionOnlyInlineUpdate(UpdateRozGridInlineRequest request) =>
        request.Description != null
        && request.Remarks == null
        && request.InstrumentNo == null
        && request.BankLtRef == null
        && !request.Adjustment.HasValue
        && !request.Amount.HasValue
        && !request.UsdAmount.HasValue
        && !request.Qty.HasValue
        && !request.Rate.HasValue
        && request.LibRef == null
        && !request.ProjectId.HasValue;

    private static bool IsApprovedStatusCode(string? code) =>
        code != null && (code.Equals("APPROVED", StringComparison.OrdinalIgnoreCase) ||
                         code.Equals("APPROVE", StringComparison.OrdinalIgnoreCase));

    private async Task<bool> HasActiveSettlementAsync(RoznamchaEntry entry, CancellationToken ct)
    {
        var statementIds = await RozBankSettlementParity.LoadStatementAccountIdsAsync(db, entry.TenantId, ct);
        if (RozBankSettlementParity.UsesStatementBankSettlement(entry, statementIds))
            return await RozBankSettlementParity.HasBankSettlementLinkAsync(db, entry, ct);

        if (entry.IsSettled)
            return true;

        return await db.BankStatements.AsNoTracking()
            .AnyAsync(x => x.MatchedRoznamchaEntryId == entry.Id && x.IsSettled, ct);
    }

    private async Task<bool> CanReverseSettlementAsync(RoznamchaEntry entry, CancellationToken ct)
    {
        if (entry.IsSettled || !string.IsNullOrWhiteSpace(entry.BankLtRef) || entry.EnterStatusId == 20)
            return true;
        return await HasActiveSettlementAsync(entry, ct);
    }

    private async Task<List<BankStatement>> LoadBankRowsForUnsettleAsync(RoznamchaEntry entry, CancellationToken ct)
    {
        var bankRows = await db.BankStatements
            .Where(x => x.MatchedRoznamchaEntryId == entry.Id)
            .ToListAsync(ct);
        if (bankRows.Count > 0)
            return bankRows;

        if (!string.IsNullOrWhiteSpace(entry.BankLtRef))
        {
            var reference = entry.BankLtRef.Trim();
            var byRef = await db.BankStatements
                .Where(x => x.TenantId == entry.TenantId &&
                    (x.ReferenceNumber == reference || x.BankRef == reference || x.TransactionReferenceNumber == reference) &&
                    (x.MatchedRoznamchaEntryId == null || x.MatchedRoznamchaEntryId == entry.Id))
                .Take(2)
                .ToListAsync(ct);
            if (byRef.Count > 1)
                throw new InvalidOperationException($"Cannot identify a unique bank line for {entry.Ref}.");
            if (byRef.Count == 1)
                return byRef;
        }

        var rozRef = string.IsNullOrWhiteSpace(entry.Ref) ? null : entry.Ref.Trim();
        if (rozRef == null)
            return bankRows;

        var byJournalRef = await db.BankStatements
            .Where(x => x.TenantId == entry.TenantId &&
                (x.MatchedRoznamchaEntryId == null || x.MatchedRoznamchaEntryId == entry.Id) &&
                (x.AccountNumber == rozRef || x.Remarks == rozRef))
            .Take(2)
            .ToListAsync(ct);
        if (byJournalRef.Count > 1)
            throw new InvalidOperationException($"Cannot identify a unique bank line for {entry.Ref}.");
        return byJournalRef;
    }

    private async Task ReverseBankLinkAsync(
        BankStatement bank, RoznamchaEntry entry, List<long> reversingIds, CancellationToken ct)
    {
        // The database still contains the old settled state until SaveChanges.
        // Exclude the whole selection and leave shared legacy links untouched.
        var refs = new[] { bank.ReferenceNumber, bank.BankRef, bank.TransactionReferenceNumber }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()).ToArray();
        if (refs.Length > 0 && await db.RoznamchaEntries.AsNoTracking().AnyAsync(other =>
            other.TenantId == bank.TenantId && !other.IsDeleted && other.IsSettled &&
            !reversingIds.Contains(other.Id) && other.BankLtRef != null && refs.Contains(other.BankLtRef) &&
            other.RoznamchaTypeId == entry.RoznamchaTypeId &&
            (entry.RoznamchaTypeId == 1 ? other.FromAccountId : other.ToAccountId) == bank.ChartAccountId, ct))
            throw new InvalidOperationException($"Another settled transaction shares the bank reference for {entry.Ref}.");

        bank.IsSettled = false;
        bank.IsMatched = false;
        bank.MatchedRoznamchaEntryId = null;
        var rozRef = string.IsNullOrWhiteSpace(entry.Ref) ? $"Entry #{entry.Id}" : entry.Ref.Trim();
        if (string.Equals(bank.Remarks?.Trim(), rozRef, StringComparison.OrdinalIgnoreCase)) bank.Remarks = null;
        if (string.Equals(bank.AccountNumber?.Trim(), Clean(rozRef, 50), StringComparison.OrdinalIgnoreCase)) bank.AccountNumber = null;
        bank.UpdatedByUserId = current.UserId;
        bank.UpdatedOnUtc = DateTime.UtcNow;
    }

    public async Task UpdateRozGridInlineAsync(long id, UpdateRozGridInlineRequest request, CancellationToken ct = default)
    {
        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(
            x => x.Id == id && x.TenantId == current.TenantId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Transaction was not found.");
        var descriptionOnly = IsDescriptionOnlyInlineUpdate(request);
        if (await HasActiveSettlementAsync(entry, ct) && !descriptionOnly)
            throw new InvalidOperationException("Settled transaction is final and cannot be edited. Reverse its settlement through the authorized Unsettle workflow first.");

        var touched = false;
        if (request.Description != null)
        {
            entry.Descriptions = Clean(request.Description, 2000);
            touched = true;
        }
        if (request.Remarks != null)
        {
            entry.Remarks = Clean(request.Remarks, 2000);
            touched = true;
        }
        if (request.InstrumentNo != null)
        {
            entry.InstrumentNo = Clean(request.InstrumentNo, 100);
            entry.IsManual = true;
            touched = true;
        }
        if (request.BankLtRef != null)
        {
            var cleanedBankRef = Clean(request.BankLtRef, 100);
            entry.BankLtRef = cleanedBankRef;
            touched = true;
            if (entry.RoznamchaTypeId == 2 && !string.IsNullOrWhiteSpace(cleanedBankRef))
                await ApplyReceiptManualBankRefAsync(entry, cleanedBankRef, request.Comments, ct);
        }
        if (request.Adjustment.HasValue)
        {
            entry.Adjustment = decimal.Round(request.Adjustment.Value, 2, MidpointRounding.AwayFromZero);
            touched = true;
        }
        if (request.Amount.HasValue)
        {
            entry.Amount = decimal.Round(request.Amount.Value, 2, MidpointRounding.AwayFromZero);
            touched = true;
        }
        if (request.UsdAmount.HasValue)
        {
            entry.UsdAmount = decimal.Round(request.UsdAmount.Value, 2, MidpointRounding.AwayFromZero);
            touched = true;
        }
        if (request.Qty.HasValue)
        {
            entry.Qty = decimal.Round(request.Qty.Value, 2, MidpointRounding.AwayFromZero);
            touched = true;
        }
        if (request.Rate.HasValue)
        {
            entry.Rate = decimal.Round(request.Rate.Value, 2, MidpointRounding.AwayFromZero);
            touched = true;
        }
        if (request.LibRef != null)
        {
            entry.LibRef = Clean(request.LibRef, 200);
            touched = true;
        }
        if (request.ProjectId.HasValue)
        {
            entry.ProjectId = request.ProjectId;
            touched = true;
        }

        if (!touched)
            throw new InvalidOperationException("No grid changes were provided.");

        entry.UpdatedOnUtc = DateTime.UtcNow;
        entry.UpdatedByUserId = current.UserId;
        await db.SaveChangesAsync(ct);
    }

    private async Task ApplyReceiptManualBankRefAsync(
        RoznamchaEntry entry, string cleanedBankRef, string? comments, CancellationToken ct)
    {
        var comment = Clean(comments, 2000);
        if (string.IsNullOrWhiteSpace(comment))
            throw new InvalidOperationException("A comment is required for manual settlement.");

        var now = DateTime.UtcNow;
        var manualSettleStatusId = await RozManualSettleStatus.ResolveWriteStatusIdAsync(
            db, current.TenantId, "Receipt", RozManualSettleStatus.SettledStatusId, ct,
            entry.FromAccountId, entry.ToAccountId);
        if (cleanedBankRef.Contains("SA-CO-", StringComparison.OrdinalIgnoreCase))
        {
            var copay = await db.CopayStatements.FirstOrDefaultAsync(
                x => x.TenantId == current.TenantId && x.Ref == cleanedBankRef, ct)
                ?? throw new InvalidOperationException($"Copay reference {cleanedBankRef} was not found.");
            copay.IsSettled = true;
            copay.IsManual = true;
            copay.StatusId = 1083;
            copay.CopayRef = entry.Ref;
            copay.MatchedRoznamchaEntryId = entry.Id;
            copay.UpdatedByUserId = current.UserId;
            copay.UpdatedOnUtc = now;
            entry.IsSettled = true;
            entry.IsManual = true;
            entry.IsApproved = true;
            entry.IsLocked = true;
            entry.EnterStatusId = 1084;
            db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
            {
                TenantId = current.TenantId,
                RoznamchaEntryId = entry.Id,
                Action = "ManualSettledCopay",
                Notes = $"Manual settled with copay reference {cleanedBankRef}. {comment}",
                StatusId = 1084,
                ProcessedByUserId = current.UserId,
                ProcessedOnUtc = now
            });
            return;
        }

        var bank = await db.BankStatements.FirstOrDefaultAsync(x =>
            x.TenantId == current.TenantId &&
            (x.ReferenceNumber == cleanedBankRef || x.BankRef == cleanedBankRef), ct)
            ?? throw new InvalidOperationException($"Bank statement reference {cleanedBankRef} was not found.");
        if (bank.IsSettled && bank.MatchedRoznamchaEntryId != entry.Id)
            throw new InvalidOperationException($"Bank statement {cleanedBankRef} is already settled.");
        bank.IsManual = true;
        BankStatementRozSettlement.ApplySettledReceiptLink(bank, entry, current.UserId, now, manualSettleStatusId);
        entry.IsSettled = true;
        entry.IsManual = true;
        entry.IsApproved = true;
        entry.IsLocked = true;
        entry.EnterStatusId = manualSettleStatusId;
        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = current.TenantId,
            RoznamchaEntryId = entry.Id,
            Action = "ManualSettledBank",
            Notes = $"Manual settled with bank statement reference {cleanedBankRef}. {comment}",
            StatusId = manualSettleStatusId,
            ProcessedByUserId = current.UserId,
            ProcessedOnUtc = now
        });
    }

    public Task<(Stream Stream, string ContentType, string FileName)?> OpenLegacyEntryFileAsync(long id, CancellationToken ct = default) =>
        OpenLegacyEntryFileForEntryIdAsync(id, requireTenantMatch: true, ct);

    private async Task<(Stream Stream, string ContentType, string FileName)?> OpenLegacyEntryFileForEntryIdAsync(
        long id, bool requireTenantMatch, CancellationToken ct)
    {
        var query = db.RoznamchaEntries.AsNoTracking().Where(x => x.Id == id && !x.IsDeleted);
        if (requireTenantMatch)
            query = query.Where(x => x.TenantId == current.TenantId);
        var entry = await query.FirstOrDefaultAsync(ct);
        if (entry == null) return null;

        foreach (var candidate in LegacyStorageCandidates(entry.Attachment, entry.ImagePath))
        {
            var opened = await TryOpenStoredPathAsync(candidate, entry.CreatedOnUtc, ct);
            if (opened != null) return opened;
        }

        var documentRows = await db.AccountsEntryDocuments.AsNoTracking()
            .Where(x => x.RoznamchaEntryId == id)
            .OrderBy(x => x.Id)
            .Select(x => new { x.StoredPath, x.UploadedOnUtc })
            .ToListAsync(ct);
        foreach (var document in documentRows)
        {
            var opened = await TryOpenStoredPathAsync(document.StoredPath, document.UploadedOnUtc, ct);
            if (opened != null) return opened;
        }

        if (!string.IsNullOrWhiteSpace(entry.Ref))
        {
            var trimmedRef = entry.Ref.Trim();
            var tenantId = current.TenantId;
            var processPaths = await db.BillingDocumentProcesses.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.EntryRef == trimmedRef &&
                    (tenantId <= 0 || row.TenantId == null || row.TenantId == tenantId))
                .OrderByDescending(row => row.Id)
                .Select(row => new { row.AttachmentPath, row.Attachment, row.CreatedDate })
                .ToListAsync(ct);
            foreach (var process in processPaths)
            {
                var storedPath = ResolveDocumentProcessStoragePath(process.AttachmentPath, process.Attachment);
                if (string.IsNullOrWhiteSpace(storedPath)) continue;
                var opened = await TryOpenStoredPathAsync(storedPath, process.CreatedDate, ct);
                if (opened != null) return opened;
            }
        }

        var libraryDocumentIds = await db.RoznamchaLibraryDocuments.AsNoTracking()
            .Where(x => x.RoznamchaEntryId == id)
            .OrderBy(x => x.Id)
            .Select(x => x.LibraryDocumentId)
            .ToListAsync(ct);
        foreach (var libraryDocumentId in libraryDocumentIds)
        {
            if (libraryDocumentId <= 0) continue;
            var libraryFile = await library.GetDocumentFileAsync(libraryDocumentId, activeOnly: true, assetKind: "Document", ct);
            if (libraryFile == null || !System.IO.File.Exists(libraryFile.Value.Path)) continue;
            var stream = OpenReadStream(libraryFile.Value.Path);
            return (stream, libraryFile.Value.ContentType, libraryFile.Value.FileName);
        }

        var unmatchedNames = LegacyStorageCandidates(entry.Attachment, entry.ImagePath)
            .Select(candidate => Path.GetFileName(NormalizeStoragePath(candidate)))
            .Concat(documentRows.Select(d => Path.GetFileName(NormalizeStoragePath(d.StoredPath ?? string.Empty))))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var fileName in unmatchedNames)
        {
            var opened = await TryOpenViaLibraryCatalogAsync(fileName, entry.CreatedOnUtc, ct);
            if (opened != null) return opened;
        }

        return null;
    }

    private async Task<(Stream Stream, string ContentType, string FileName)?> TryOpenStoredPathAsync(
        string? storedPath, DateTime? referenceUtc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return null;

        var stored = await files.OpenAccountsFileAsync(storedPath, ct);
        if (stored != null)
        {
            var fileName = Path.GetFileName(storedPath.Replace('\\', '/')) ?? storedPath;
            return (stored.Value.Stream, stored.Value.ContentType, fileName);
        }

        var normalized = NormalizeStoragePath(storedPath);
        var baseName = Path.GetFileName(normalized);
        var resolved = await library.ResolveStoredFileAsync(
            storedPath, baseName, GetAttachmentMimeType(baseName), referenceUtc, ct);
        if (resolved != null && System.IO.File.Exists(resolved.Value.Path))
        {
            var stream = OpenReadStream(resolved.Value.Path);
            return (stream, resolved.Value.ContentType, resolved.Value.FileName);
        }

        if (!string.IsNullOrWhiteSpace(baseName))
        {
            var viaCatalog = await TryOpenViaLibraryCatalogAsync(baseName, referenceUtc, ct);
            if (viaCatalog != null) return viaCatalog;
        }

        return null;
    }

    private async Task<(Stream Stream, string ContentType, string FileName)?> TryOpenViaLibraryCatalogAsync(
        string storedFileName, DateTime? referenceUtc, CancellationToken ct)
    {
        var normalized = NormalizeStoragePath(storedFileName);
        var tenantId = current.TenantId;
        if (tenantId <= 0) return null;

        var libraryDocumentIds = await db.LibraryDocuments.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && x.AssetKind == "Document"
                && (x.StoredFileName == storedFileName
                    || x.StoredFileName == normalized
                    || x.OriginalFileName == storedFileName))
            .OrderByDescending(x => x.Id)
            .Select(x => x.Id)
            .Take(5)
            .ToListAsync(ct);

        foreach (var libraryDocumentId in libraryDocumentIds)
        {
            var libraryFile = await library.GetDocumentFileAsync(libraryDocumentId, activeOnly: true, assetKind: "Document", ct);
            if (libraryFile == null || !System.IO.File.Exists(libraryFile.Value.Path)) continue;
            var stream = OpenReadStream(libraryFile.Value.Path);
            return (stream, libraryFile.Value.ContentType, libraryFile.Value.FileName);
        }

        var matched = await library.ResolveStoredFileAsync(
            storedFileName, storedFileName, GetAttachmentMimeType(storedFileName), referenceUtc, ct);
        if (matched == null || !System.IO.File.Exists(matched.Value.Path)) return null;
        var matchedStream = OpenReadStream(matched.Value.Path);
        return (matchedStream, matched.Value.ContentType, matched.Value.FileName);
    }

    private static FileStream OpenReadStream(string path) =>
        new(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);

    private static IEnumerable<string> LegacyStorageCandidates(string? attachment, string? imagePath)
    {
        if (LooksLikeStoredFilePath(attachment))
            yield return attachment!.Trim();
        if (LooksLikeStoredFilePath(imagePath))
        {
            var trimmed = imagePath!.Trim();
            if (!string.Equals(trimmed, attachment?.Trim(), StringComparison.OrdinalIgnoreCase))
                yield return trimmed;
        }
    }

    private static string? FirstUncoveredLegacyStoragePath(
        string? attachment,
        string? imagePath,
        IReadOnlyList<string?> storedPaths)
    {
        foreach (var candidate in LegacyStorageCandidates(attachment, imagePath))
        {
            if (!storedPaths.Any(path => StoragePathsEquivalent(path, candidate)))
                return candidate;
        }

        return null;
    }

    private static bool LooksLikeStoredFilePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return trimmed.Contains('/', StringComparison.Ordinal) ||
               trimmed.Contains('\\', StringComparison.Ordinal) ||
               trimmed.Contains('.', StringComparison.Ordinal);
    }

    public async Task<PaymentRozInventoryCompletionDto> GetPaymentRozInventoryCompletionAsync(long paymentId, CancellationToken ct = default)
    {
        var payment = await db.RoznamchaEntries.AsNoTracking()
            .Where(entry => entry.TenantId == current.TenantId && entry.Id == paymentId && !entry.IsDeleted)
            .Select(entry => new
            {
                entry.Id,
                entry.Ref,
                entry.LotNumber,
                entry.Amount,
                entry.CurrencyId,
                entry.FromAccountId,
                entry.ToAccountId,
                entry.TransDate,
                entry.Descriptions,
                entry.StockReceiptId,
                entry.Qty,
                entry.RoznamchaTypeId,
                entry.ProjectId,
            })
            .SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Payment was not found.");

        await EnsurePaymentInventoryCompletionEligibleAsync(payment.RoznamchaTypeId, payment.ProjectId, payment.StockReceiptId, ct);

        if (payment.ToAccountId is not > 0)
            throw new InvalidOperationException("Payment product (To Account) is missing.");

        var totalQty = payment.Qty ?? 0;
        if (totalQty <= 0)
            throw new InvalidOperationException("Payment quantity must be greater than zero before inventory assignment.");

        var assignedQty = await db.SaleRoznamchaInventoryPlatformBatches.AsNoTracking()
            .Where(batch => batch.TenantId == current.TenantId && batch.RoznamchaEntryId == payment.Id)
            .SumAsync(batch => batch.TotalQuantity, ct);

        var productAccount = await db.AccountsChartAccounts.AsNoTracking()
            .Where(row => row.TenantId == current.TenantId && row.Id == payment.ToAccountId.Value)
            .Select(row => new { row.AccountName, row.AccountNumber, row.AccountCode, row.ParentId })
            .SingleOrDefaultAsync(ct);

        var posted = await BuildPostedPlatformBatchesAsync(payment.Id, ct);
        var remaining = Math.Max(0, totalQty - assignedQty);

        return new PaymentRozInventoryCompletionDto
        {
            PaymentId = payment.Id,
            LotNumber = payment.LotNumber,
            ReferenceNo = payment.Ref,
            PaymentAmount = payment.Amount ?? 0,
            CurrencyId = payment.CurrencyId,
            FromAccountId = payment.FromAccountId,
            ToAccountId = payment.ToAccountId,
            DepartmentChartAccountId = productAccount?.ParentId,
            ProductName = productAccount?.AccountName,
            ProductCode = productAccount?.AccountNumber ?? productAccount?.AccountCode,
            TotalQuantity = totalQty,
            AssignedQuantity = assignedQty,
            RemainingQuantity = remaining,
            PurchasedDate = payment.TransDate,
            Description = payment.Descriptions,
            PostedBatches = posted,
            IsComplete = remaining <= 0,
        };
    }

    public async Task<PaymentRozInventoryCompletionDto> PostPaymentRozPlatformSplitsAsync(
        long paymentId,
        PostPaymentRozPlatformSplitsRequest request,
        CancellationToken ct = default)
    {
        if (request.Splits == null || request.Splits.Count == 0)
            throw new InvalidOperationException("Add at least one platform row with quantity.");

        var payment = await db.RoznamchaEntries
            .FirstOrDefaultAsync(entry => entry.TenantId == current.TenantId && entry.Id == paymentId && !entry.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Payment was not found.");

        await EnsurePaymentInventoryCompletionEligibleAsync(
            payment.RoznamchaTypeId,
            payment.ProjectId,
            payment.StockReceiptId,
            ct);

        if (payment.ToAccountId is not int chartAccountId)
            throw new InvalidOperationException("Payment product (To Account) is missing.");

        var totalQty = payment.Qty ?? 0;
        if (totalQty <= 0)
            throw new InvalidOperationException("Payment quantity must be greater than zero.");

        var assignedBefore = await db.SaleRoznamchaInventoryPlatformBatches.AsNoTracking()
            .Where(batch => batch.TenantId == current.TenantId && batch.RoznamchaEntryId == payment.Id)
            .SumAsync(batch => batch.TotalQuantity, ct);

        var splitQty = request.Splits.Sum(split => split.Quantity);
        if (splitQty <= 0)
            throw new InvalidOperationException("Platform quantities must be greater than zero.");
        if (assignedBefore + splitQty > totalQty)
            throw new InvalidOperationException($"Only {totalQty - assignedBefore:N4} units remain to assign to platforms.");

        var lotNumber = payment.LotNumber
            ?? throw new InvalidOperationException("Payment lot number is missing. Select product and save payment again.");

        var paymentTotal = payment.Amount ?? 0;
        var productLabel = await db.AccountsChartAccounts.AsNoTracking()
            .Where(row => row.Id == chartAccountId)
            .Select(row => row.AccountName)
            .SingleOrDefaultAsync(ct) ?? "Product";

        await ExecuteInTransactionAsync(async () =>
        {
            foreach (var split in request.Splits)
            {
                if (split.PlatformId <= 0 || split.ProductCategoryId <= 0 || split.Quantity <= 0)
                    throw new InvalidOperationException("Each row needs company, platform, category, and quantity.");

                await saleRoznamchaInventory.ValidatePlatformCategoryMappingAsync(
                    split.PlatformId,
                    split.ProductCategoryId,
                    ct);

                var platformName = await db.SaleRoznamchaPlatforms.AsNoTracking()
                    .Where(row => row.TenantId == current.TenantId && row.Id == split.PlatformId)
                    .Select(row => row.Name)
                    .SingleOrDefaultAsync(ct)
                    ?? throw new InvalidOperationException("Selected platform was not found.");

                var lineCost = totalQty > 0
                    ? decimal.Round(paymentTotal * (split.Quantity / totalQty), 2, MidpointRounding.AwayFromZero)
                    : 0m;

                var catalogProductId = split.ProductId > 0
                    ? split.ProductId
                    : await saleRoznamchaInventory.ResolveProductIdInCategoryAsync(
                        chartAccountId,
                        split.ProductCategoryId,
                        split.PlatformId,
                        ct);

                if (split.ProductId > 0)
                {
                    await saleRoznamchaInventory.ValidatePlatformProductSelectionAsync(
                        split.ProductId,
                        split.PlatformId,
                        split.ProductCategoryId,
                        ct);
                }

                var catalogProductName = await db.SaleRoznamchaProducts.AsNoTracking()
                    .Where(row => row.TenantId == current.TenantId && row.Id == catalogProductId)
                    .Select(row => row.Name)
                    .SingleOrDefaultAsync(ct) ?? productLabel;

                var batchEntity = new SaleRoznamchaInventoryPlatformBatch
                {
                    TenantId = current.TenantId,
                    RoznamchaEntryId = payment.Id,
                    PlatformId = split.PlatformId,
                    ProductCategoryId = split.ProductCategoryId,
                    LotNumber = lotNumber,
                    Reference = payment.Ref,
                    ProductCount = 1,
                    TotalQuantity = split.Quantity,
                    TotalPurchaseCost = lineCost,
                    CurrencyId = payment.CurrencyId ?? throw new InvalidOperationException("Payment currency is required."),
                    FromAccountId = payment.FromAccountId ?? throw new InvalidOperationException("Payment from account is required."),
                    PurchasedDate = payment.TransDate,
                    Description = $"{catalogProductName} × {split.Quantity:N0} on {platformName}",
                    CreatedByUserId = current.UserId,
                    CreatedOnUtc = DateTime.UtcNow,
                };
                db.SaleRoznamchaInventoryPlatformBatches.Add(batchEntity);
                await db.SaveChangesAsync(ct);

                await saleRoznamchaInventory.AddStockAsync(catalogProductId, new AddSaleRoznamchaStockRequest
                {
                    PlatformId = split.PlatformId,
                    ProductCategoryId = split.ProductCategoryId,
                    Quantity = split.Quantity,
                    TotalPurchaseCost = lineCost,
                    CurrencyId = payment.CurrencyId,
                    FromAccountId = payment.FromAccountId,
                    ToAccountId = chartAccountId,
                    PurchasedDate = payment.TransDate,
                    Description = payment.Descriptions,
                    Reference = payment.Ref,
                    LotNumber = lotNumber,
                    RoznamchaEntryId = payment.Id,
                    PlatformBatchId = batchEntity.Id,
                }, ct);
            }

            payment.UpdatedOnUtc = DateTime.UtcNow;
            payment.UpdatedByUserId = current.UserId;
            await db.SaveChangesAsync(ct);
        }, ct);

        return await GetPaymentRozInventoryCompletionAsync(paymentId, ct);
    }

    private async Task EnsurePaymentInventoryCompletionEligibleAsync(
        int? roznamchaTypeId,
        int? projectId,
        long? stockReceiptId,
        CancellationToken ct)
    {
        var typeCode = await db.AccountsRoznamchaTypes.AsNoTracking()
            .Where(type => type.Id == roznamchaTypeId)
            .Select(type => type.Code)
            .SingleOrDefaultAsync(ct);
        if (!string.Equals(typeCode, "PAYMENT", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only Payment Roz entries support inventory completion.");
        if (!await IsEMarketingProjectAsync(projectId, ct))
            throw new InvalidOperationException("This payment is not an E-Marketing purchase.");
        if (stockReceiptId.HasValue)
            throw new InvalidOperationException("Installment payments against an existing lot do not use inventory completion.");
    }

    private async Task<int?> ResolveDepartmentChartAccountIdAsync(
        int? paymentToAccountId,
        IReadOnlyList<PaymentRozInventoryPurchaseLineState> lines,
        CancellationToken ct)
    {
        var productAccountId = lines.FirstOrDefault()?.ChartAccountId ?? paymentToAccountId;
        if (!productAccountId.HasValue) return null;

        return await db.AccountsChartAccounts.AsNoTracking()
            .Where(account => account.TenantId == current.TenantId && account.Id == productAccountId.Value)
            .Select(account => account.ParentId)
            .SingleOrDefaultAsync(ct);
    }

    private async Task<IReadOnlyList<PaymentRozInventoryPostedBatchDto>> BuildPostedPlatformBatchesAsync(
        long paymentId,
        CancellationToken ct)
    {
        var batches = await (
            from batch in db.SaleRoznamchaInventoryPlatformBatches.AsNoTracking()
            join platform in db.SaleRoznamchaPlatforms.AsNoTracking()
                on new { batch.TenantId, PlatformId = batch.PlatformId } equals new { platform.TenantId, PlatformId = platform.Id }
            where batch.TenantId == current.TenantId && batch.RoznamchaEntryId == paymentId
            orderby batch.CreatedOnUtc
            select new { batch, platform.Name }
        ).ToListAsync(ct);

        if (batches.Count == 0) return [];

        var result = new List<PaymentRozInventoryPostedBatchDto>();
        foreach (var row in batches)
        {
            var receiptIds = await db.SaleRoznamchaStockReceipts.AsNoTracking()
                .Where(receipt => receipt.TenantId == current.TenantId && receipt.PlatformBatchId == row.batch.Id)
                .OrderBy(receipt => receipt.Id)
                .Select(receipt => receipt.Id)
                .ToListAsync(ct);
            result.Add(new PaymentRozInventoryPostedBatchDto
            {
                InventoryEntryId = -row.batch.Id,
                PlatformId = row.batch.PlatformId,
                PlatformName = row.Name,
                ProductCount = row.batch.ProductCount,
                TotalQuantity = row.batch.TotalQuantity,
                TotalPurchaseCost = row.batch.TotalPurchaseCost,
                StockReceiptIds = receiptIds,
            });
        }

        return result;
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];
}
